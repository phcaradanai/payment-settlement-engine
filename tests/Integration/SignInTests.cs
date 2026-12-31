using Pse.Tests.TestKit;

namespace Pse.Tests.Integration;

/// <summary>ADR 0009: staff sign in with the account of their company.</summary>
public sealed class SignInTests : IAsyncLifetime
{
    private sealed class Sso(string authority) : PseSystem
    {
        protected override Dictionary<string, string?> Extra => new()
        {
            ["Sso:Authority"] = authority, ["Sso:ClientId"] = CompanyLogin.ClientId, ["Sso:ClientSecret"] = CompanyLogin.ClientSecret, ["Sso:RequiredAmr:0"] = "mfa",
            ["Access:StaffKeys"] = "false",
        };
    }

    private readonly CompanyLogin company = new();
    private readonly PseSystem system;
    public SignInTests() => system = new Sso(company.Url);
    public async Task InitializeAsync() { await company.StartAsync(); await system.InitializeAsync(); }
    public async Task DisposeAsync() { await system.DisposeAsync(); await company.DisposeAsync(); }

    private Browser NewBrowser() => new(system.ApiUrl);
    private static readonly string[] Mfa = ["pwd", "mfa"];
    private async Task<Browser> SignedInAsync(string subject, string name, string role)
    {
        company.SignedIn = new(subject, name, [role, "something-else"], Mfa);
        var browser = NewBrowser();
        Assert.Equal("/", await browser.SignInAsync());
        return browser;
    }

    [Fact]
    public async Task A_person_signs_in_works_and_signs_out()
    {
        using var browser = NewBrowser();
        company.SignedIn = new("s-1", "Olivia", ["pse-operator"], Mfa);
        Assert.Equal("/settlement?tab=open", await browser.SignInAsync("/v1/session/start?returnTo=%2Fsettlement%3Ftab%3Dopen"));
        var cookie = Assert.Single(browser.SetCookies, c => c.StartsWith("__Host-pse=", StringComparison.Ordinal)).ToLowerInvariant();
        foreach (var flag in new[] { "httponly", "secure", "samesite=strict", "path=/" }) Assert.Contains(flag, cookie);
        // Nothing of the provider stays behind in the browser.
        Assert.Equal(["__Host-pse"], browser.Cookies.Keys);

        var me = (await browser.Api(HttpMethod.Get, "/v1/me")).Expect(200);
        Assert.Equal(("olivia", "operator"), (me.Text("name"), me.Text("role")));
        (await browser.Api(HttpMethod.Post, "/v1/admin/merchants", new { name = "New Shop", fee_bps = 200 })).Expect(201);
        (await browser.Api(HttpMethod.Post, "/v1/admin/staff/" + Guid.NewGuid() + "/disable", new { reason = "x" })).Expect(403);

        var token = browser.Cookies["__Host-pse"];
        var goodbye = (await browser.Api(HttpMethod.Post, "/v1/session/end")).Expect(200).Text("provider_sign_out_url");
        Assert.StartsWith(company.Url + "/end?client_id=pse-console", goodbye);
        Assert.Contains("&id_token_hint=ey", goodbye); // Without it the provider asks "do you want to sign out?", and who walks away stays signed in.
        Assert.Equal(0, await system.ScalarAsync("select count(*) from pay.staff_session where id_token is not null"));
        Assert.Empty(browser.Cookies);
        browser.Cookies["__Host-pse"] = token; // Signing out ends the session itself and not only the cookie.
        (await browser.Api(HttpMethod.Get, "/v1/me")).Expect(401);
        Assert.Equal(2, await system.ScalarAsync("select count(*) from ops.audit where actor = 'olivia' and action in ('staff.sign_in', 'staff.sign_out') and outcome = 'OK'"));
        Assert.Equal(0, await system.ScalarAsync("select count(*) from pay.staff_session where encode(token_hash, 'hex') = @token", new { token }));
    }

    [Theory]
    [InlineData("no_role", new string[0], new[] { "mfa" })]
    [InlineData("several_roles", new[] { "pse-operator", "pse-approver" }, new[] { "mfa" })]
    [InlineData("second_factor_required", new[] { "pse-operator" }, new[] { "pwd" })]
    public async Task Who_may_not_come_in_is_told_why_and_it_is_recorded(string code, string[] roles, string[] methods)
    {
        company.SignedIn = new("s-2", "maria", roles, methods);
        using var browser = NewBrowser();
        Assert.Equal($"/?sign_in={code}", await browser.SignInAsync());
        Assert.Empty(browser.Cookies);
        Assert.Equal(1, await system.ScalarAsync("select count(*) from ops.audit where actor = 'maria' and action = 'staff.sign_in' and outcome = 'DENIED'"));
    }

    [Theory]
    [InlineData("nonce")] [InlineData("audience")] [InlineData("issuer")] [InlineData("expired")] [InlineData("signature")]
    public async Task An_id_token_that_is_not_for_us_opens_nothing(string damage)
    {
        company.Damage = damage;
        using var browser = NewBrowser();
        Assert.Equal("/?sign_in=failed", await browser.SignInAsync());
        Assert.DoesNotContain("__Host-pse", browser.Cookies.Keys);
        Assert.Equal(0, await system.ScalarAsync("select count(*) from pay.staff_session"));
    }

    /// <summary>Otherwise someone could send you a link that signs you in as them, and you would work under their name.</summary>
    [Fact]
    public async Task A_sign_in_that_another_browser_began_cannot_be_finished_here()
    {
        using var mine = NewBrowser();
        using var other = NewBrowser();
        using var start = await other.SendAsync(HttpMethod.Get, "/v1/session/start", site: null);
        using var atCompany = await other.SendAsync(HttpMethod.Get, start.Headers.Location!.ToString(), site: null);
        Assert.Equal("/?sign_in=failed", await mine.SignInAsync(atCompany.Headers.Location!.ToString()));
        Assert.Empty(mine.Cookies);
    }

    [Theory]
    [InlineData("https://evil.test/")] [InlineData("//evil.test/")] [InlineData("/\\evil.test/")] [InlineData("evil")]
    public async Task Signing_in_never_leads_to_another_site(string target)
    {
        using var browser = NewBrowser();
        Assert.Equal("/", await browser.SignInAsync("/v1/session/start?returnTo=" + Uri.EscapeDataString(target)));
    }

    [Fact]
    public async Task Another_site_cannot_use_the_session_of_a_signed_in_browser()
    {
        using var browser = await SignedInAsync("s-3", "omar", "pse-operator");
        var body = new { name = "Shop", fee_bps = 1 };
        foreach (var (site, origin) in new (string?, string?)[] { ("cross-site", null), ("same-site", null), ("none", null), (null, null), (null, "https://evil.test"), (null, "null") })
            Assert.Equal("cross_site_request", (await browser.Api(HttpMethod.Post, "/v1/admin/merchants", body, site, origin)).Expect(403).Code);
        (await browser.Api(HttpMethod.Post, "/v1/admin/merchants", body, null, system.ApiUrl)).Expect(201);
        (await browser.Api(HttpMethod.Get, "/v1/me", site: "cross-site")).Expect(200); // Reading changes nothing, and the other site cannot see the answer.
    }

    [Fact]
    public async Task A_session_ends_when_it_is_idle_and_when_the_day_is_over()
    {
        using var browser = await SignedInAsync("s-4", "nina", "pse-auditor");
        await system.Db.Owner.ExecuteAsync("update pay.staff_session set last_seen_at = now() - interval '14 minutes'");
        // The console asks for news every few seconds. That alone would keep an abandoned screen open for the whole day.
        (await browser.Api(HttpMethod.Get, "/v1/me")).Expect(200);
        Assert.Equal(0, await system.ScalarAsync("select count(*) from pay.staff_session where last_seen_at > now() - interval '1 minute'"));
        (await browser.Api(HttpMethod.Get, "/v1/me", byPerson: true)).Expect(200);
        Assert.Equal(1, await system.ScalarAsync("select count(*) from pay.staff_session where last_seen_at > now() - interval '1 minute'"));
        await system.Db.Owner.ExecuteAsync("update pay.staff_session set last_seen_at = now() - interval '16 minutes'");
        (await browser.Api(HttpMethod.Get, "/v1/me")).Expect(401);
        await system.Db.Owner.ExecuteAsync("update pay.staff_session set last_seen_at = now(), expires_at = now() - interval '1 second'");
        (await browser.Api(HttpMethod.Get, "/v1/me")).Expect(401);
    }

    /// <summary>The company's own session lives longer than ours. Whoever finds the screen must not get back in with one click.</summary>
    [Fact]
    public async Task After_a_session_ran_out_the_company_asks_again_who_this_is()
    {
        using var browser = await SignedInAsync("s-9", "pim", "pse-operator");
        company.AuthenticatedAt = DateTimeOffset.UtcNow.AddHours(-2);
        Assert.Equal("/", await browser.SignInAsync());
        Assert.Equal(0, company.AskedAgain); // Another tab, and nobody was away.

        await system.Db.Owner.ExecuteAsync("update pay.staff_session set last_seen_at = now() - interval '16 minutes'");
        using (var start = await browser.SendAsync(HttpMethod.Get, "/v1/session/start", site: null))
        {
            // Taking the question out of the address on the way does not help: the ID token says when the password was typed.
            var tampered = start.Headers.Location!.ToString().Replace("prompt=login", "", StringComparison.Ordinal);
            Assert.Equal("/?sign_in=sign_in_again", await browser.SignInAsync(tampered));
        }
        Assert.Equal(0, company.AskedAgain);
        Assert.Equal("/", await browser.SignInAsync());
        Assert.Equal(1, company.AskedAgain);
        (await browser.Api(HttpMethod.Get, "/v1/me")).Expect(200);
    }

    [Fact]
    public async Task Signing_out_also_works_after_the_session_ran_out()
    {
        using var browser = await SignedInAsync("s-10", "ploy", "pse-operator");
        await system.Db.Owner.ExecuteAsync("update pay.staff_session set last_seen_at = now() - interval '16 minutes'");
        Assert.Equal("cross_site_request", (await browser.Api(HttpMethod.Post, "/v1/session/end", site: "cross-site")).Expect(403).Code);
        Assert.Contains("&id_token_hint=ey", (await browser.Api(HttpMethod.Post, "/v1/session/end")).Expect(200).Text("provider_sign_out_url"));
        Assert.Equal(1, await system.ScalarAsync("select count(*) from ops.audit where actor = 'ploy' and action = 'staff.sign_out'"));
        Assert.DoesNotContain("id_token_hint", (await browser.Api(HttpMethod.Post, "/v1/session/end")).Expect(200).Text("provider_sign_out_url"));
    }

    [Fact]
    public async Task A_person_who_is_locked_out_is_out_at_once_and_stays_out()
    {
        using var leaving = await SignedInAsync("s-5", "lee", "pse-operator");
        using var approver = await SignedInAsync("s-6", "anan", "pse-approver");
        var staff = (await approver.Api(HttpMethod.Get, "/v1/admin/staff")).Expect(200).Json.EnumerateArray().ToDictionary(s => s.GetProperty("name").GetString()!);
        Assert.Equal(1, staff["lee"].GetProperty("open_sessions").GetInt32());
        Assert.Equal("four_eyes", (await approver.Api(HttpMethod.Post, $"/v1/admin/staff/{staff["anan"].GetProperty("id")}/disable", new { reason = "me" })).Expect(403).Code);
        Assert.Equal("reason_required", (await approver.Api(HttpMethod.Post, $"/v1/admin/staff/{staff["lee"].GetProperty("id")}/disable", new { reason = " " })).Expect(422).Code);
        (await approver.Api(HttpMethod.Post, $"/v1/admin/staff/{staff["lee"].GetProperty("id")}/disable", new { reason = "left the company" })).Expect(204);
        (await leaving.Api(HttpMethod.Get, "/v1/me")).Expect(401);
        company.SignedIn = new("s-5", "lee", ["pse-operator"], Mfa);
        Assert.Equal("/?sign_in=account_disabled", await leaving.SignInAsync());
        (await approver.Api(HttpMethod.Post, $"/v1/admin/staff/{staff["lee"].GetProperty("id")}/enable", new { reason = "came back" })).Expect(204);
        Assert.Equal("/", await leaving.SignInAsync());
    }

    /// <summary>Approval compares names. Neither a new user name nor a new role may turn one person into two, and two people never share a name.</summary>
    [Fact]
    public async Task A_person_stays_the_same_person_for_the_four_eyes_rule()
    {
        var (id, user) = await system.NewMerchantAsync("shop", 300);
        await user.CapturedAsync(10_000);
        var statement = await system.CutStatementAsync();
        using var before = await SignedInAsync("s-7", "sam", "pse-operator");
        (await before.Api(HttpMethod.Post, "/v1/admin/reconciliation/import", new { source = "mock", csv = statement.Csv, coverage_through = statement.CoverageThrough })).Expect(201);
        var batch = (await before.Api(HttpMethod.Post, "/v1/admin/settlements", new { merchant_id = id })).Expect(201);
        var approve = new { expected_amount_minor = batch.Long("amount_minor") };

        using var promoted = await SignedInAsync("s-7", "samantha", "pse-approver");
        Assert.Equal("sam", (await promoted.Api(HttpMethod.Get, "/v1/me")).Expect(200).Text("name"));
        Assert.Equal("four_eyes", (await promoted.Api(HttpMethod.Post, $"/v1/admin/settlements/{batch.Id}/approve", approve)).Expect(403).Code);

        using var namesake = await SignedInAsync("s-8", "SAM", "pse-approver");
        Assert.StartsWith("sam (", (await namesake.Api(HttpMethod.Get, "/v1/me")).Expect(200).Text("name"));
        (await namesake.Api(HttpMethod.Post, $"/v1/admin/settlements/{batch.Id}/approve", approve)).Expect(200);
        await system.WaitForBatchAsync(batch.Id, "PAID", namesake);
    }

    [Fact]
    public async Task Staff_keys_are_refused_when_they_are_switched_off_and_merchant_keys_still_work()
    {
        (await system.Operator.Get("/v1/me")).Expect(401);
        (await system.Merchant.Get("/v1/me")).Expect(200);
        Assert.Equal(1, await system.ScalarAsync("select count(*) from ops.audit where action = 'auth.key_rejected' and reason = 'staff keys are off'"));
        var options = (await system.Anonymous.Get("/v1/session/options")).Expect(200);
        Assert.Equal(("your company account", "False"), (options.Text("single_sign_on"), options.Text("staff_keys")));
    }

    /// <summary>Two copies of the API run behind one address. The one that a browser comes back to may be the other one.</summary>
    [Fact]
    public async Task A_sign_in_can_begin_at_one_copy_of_the_api_and_end_at_another()
    {
        var url = $"http://127.0.0.1:{PseSystem.FreePort()}";
        await using var second = system.NewApi(url);
        await second.StartAsync();
        using var browser = NewBrowser();
        using var start = await browser.SendAsync(HttpMethod.Get, "/v1/session/start", site: null);
        using var atCompany = await browser.SendAsync(HttpMethod.Get, start.Headers.Location!.ToString(), site: null);
        var back = atCompany.Headers.Location!;
        using var other = new Browser(url);
        foreach (var c in browser.Cookies) other.Cookies.Add(c.Key, c.Value);
        using var finished = await other.SendAsync(HttpMethod.Get, back.PathAndQuery, site: null);
        Assert.Equal("/", finished.Headers.Location!.ToString());
        (await other.Api(HttpMethod.Get, "/v1/me")).Expect(200);
    }
}
