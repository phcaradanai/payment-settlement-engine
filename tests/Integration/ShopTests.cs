using Pse.Tests.TestKit;

namespace Pse.Tests.Integration;

/// <summary>ADR 0011: a shop on its own computer, set up in the browser by somebody who has never seen an API key.</summary>
public sealed class ShopTests : IAsyncLifetime
{
    private sealed class OwnComputer(bool signUp, string? setupCode = null, int signIns = 1000) : PseSystem
    {
        // The first shop has to be the one that is set up here.
        protected override bool SeedsPeople => false;
        protected override Dictionary<string, string?> Extra => new()
        {
            ["Shop:Accounts"] = "true", ["Shop:Setup"] = "true", ["Shop:SignUp"] = signUp ? "true" : "false", ["Shop:SignUpsPerHour"] = "3", ["Shop:SetupCode"] = setupCode, ["Provider:Enabled"] = "false", ["Provider:ApiKey"] = "", ["Provider:WebhookSecrets:0"] = null, ["Access:StaffKeys"] = "false",
            ["Http:TrustedProxies:0"] = "127.0.0.1/32", ["RateLimit:SignInsPerMinute"] = $"{signIns}",
        };
    }

    private readonly OwnComputer system = new(signUp: false);
    public Task InitializeAsync() => system.InitializeAsync();
    public Task DisposeAsync() => system.DisposeAsync();

    private const string Password = "mango sticky rice";
    private static object Setup(string login = "somchai", string password = Password) => new { shop_name = "ร้านป้าสมใจ", category = "noodles", owner_name = "Somchai", login, password, promptpay_id = "081-234-5678" };
    private static async Task<bool> NeedsSetup(Browser b) => (await b.Api(HttpMethod.Get, "/v1/session/options")).Expect(200).Json.GetProperty("needs_setup").GetBoolean();
    private async Task<Browser> SignedInAsync(string login = "somchai", string password = Password)
    {
        var browser = new Browser(system.ApiUrl);
        (await browser.Api(HttpMethod.Post, "/v1/session/shop", new { login, password })).Expect(204);
        return browser;
    }
    private static Task<ApiResult> Sell(Browser b, string method = "CASH") => b.Api(HttpMethod.Post, "/v1/shop/sales", new { lines = new[] { new { quantity = 1, name = "Khao soi", unit_minor = 6_000 } }, method, total_minor = 6_000 }, key: Guid.NewGuid().ToString());

    [Fact]
    public async Task From_an_empty_installation_to_a_receipt_without_any_key()
    {
        using var owner = new Browser(system.ApiUrl);
        Assert.True(await NeedsSetup(owner));
        Assert.Equal("weak_password", (await owner.Api(HttpMethod.Post, "/v1/setup", Setup(password: "1234567890"))).Expect(422).Code);
        (await owner.Api(HttpMethod.Post, "/v1/setup", Setup(), site: "cross-site")).Expect(403);
        (await owner.Api(HttpMethod.Post, "/v1/setup", Setup())).Expect(204);
        Assert.Contains(owner.SetCookies, c => c.StartsWith("pse-shop=", StringComparison.Ordinal) && c.Contains("httponly", StringComparison.OrdinalIgnoreCase) && c.Contains("samesite=strict", StringComparison.OrdinalIgnoreCase));
        Assert.False(await NeedsSetup(owner));
        // The next one to come by gets nothing.
        using (var late = new Browser(system.ApiUrl)) Assert.Equal("already_set_up", (await late.Api(HttpMethod.Post, "/v1/setup", Setup("stranger"))).Expect(409).Code);

        var shop = (await owner.Api(HttpMethod.Get, "/v1/shop")).Expect(200).Json;
        Assert.Equal(("ร้านป้าสมใจ", "0812345678", false), (shop.GetProperty("name").GetString(), shop.GetProperty("promptpay_id").GetString(), shop.GetProperty("cards").GetBoolean()));
        var token = (await Sell(owner)).Expect(201).Json.GetProperty("sale").GetProperty("token").GetString();
        var receipt = (await system.Anonymous.Get($"/v1/receipts/{token}")).Expect(200).Json;
        Assert.False(receipt.GetProperty("simulated").GetBoolean());
        // The codes lead to the account of the shop: one with the amount for each sale, one without for the counter.
        var transfer = (await Sell(owner, "PROMPTPAY")).Expect(201).Text("promptpay");
        Assert.Contains("0066812345678", transfer, StringComparison.Ordinal);
        Assert.Contains("540560.00", transfer, StringComparison.Ordinal);
        Assert.Contains("0066812345678", shop.GetProperty("promptpay_qr").GetString(), StringComparison.Ordinal);
        Assert.Equal("cards_off", (await Sell(owner, "CARD")).Expect(409).Code);
        Assert.Equal(2, (await owner.Api(HttpMethod.Get, "/v1/shop/sales")).Json.GetProperty("items").GetArrayLength());
        // Without a provider nobody can claim to be one.
        (await system.SendWebhookAsync(new { id = "x" })).Expect(401);
    }

    [Fact]
    public async Task A_cashier_sells_and_does_nothing_else()
    {
        using var owner = new Browser(system.ApiUrl);
        (await owner.Api(HttpMethod.Post, "/v1/setup", Setup())).Expect(204);
        Assert.Equal("login_taken", (await owner.Api(HttpMethod.Post, "/v1/shop/people", new { name = "Other", login = "Somchai", password = "another long one", role = "cashier" })).Expect(409).Code);
        var person = (await owner.Api(HttpMethod.Post, "/v1/shop/people", new { name = "Nok", login = "nok", password = "till number two", role = "cashier" })).Expect(201);
        using var till = await SignedInAsync("NOK", "till number two");
        Assert.Equal("cashier", (await till.Api(HttpMethod.Get, "/v1/me")).Expect(200).Text("role"));
        var sale = (await Sell(till)).Expect(201);
        Assert.Equal("Nok", sale.Json.GetProperty("sale").GetProperty("sold_by").GetString());
        (await till.Api(HttpMethod.Get, "/v1/shop/products")).Expect(200);
        foreach (var (method, path, body) in new (HttpMethod, string, object?)[]
        {
            (HttpMethod.Post, $"/v1/shop/sales/{sale.Json.GetProperty("sale").GetProperty("id").GetGuid()}/refunds", new { }), (HttpMethod.Get, "/v1/shop/summary", null), (HttpMethod.Get, "/v1/shop/people", null),
            (HttpMethod.Put, "/v1/shop", new { }), (HttpMethod.Post, "/v1/shop/products", new { name = "x", price_minor = 1 }), (HttpMethod.Post, "/v1/merchant/api-keys/rotate", null), (HttpMethod.Get, "/v1/admin/merchants", null),
        }) (await till.Api(method, path, body, key: "k")).Expect(403);

        // Whoever counts the cash does not see beforehand what it should come to.
        var drawer = (await till.Api(HttpMethod.Post, "/v1/shop/drawer/open", new { opening_minor = 1_000 })).Expect(200);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, drawer.Json.GetProperty("expected_minor").ValueKind);
        Assert.Equal(1_000, (await till.Api(HttpMethod.Post, "/v1/shop/drawer/close", new { counted_minor = 900 })).Expect(200).Long("expected_minor"));

        // Locked out means now, not at the next sign-in.
        (await owner.Api(HttpMethod.Post, $"/v1/shop/people/{person.Id}/disable")).Expect(204);
        (await till.Api(HttpMethod.Get, "/v1/shop/products")).Expect(401);
        var self = (await owner.Api(HttpMethod.Get, "/v1/shop/people")).Json[0].GetProperty("id").GetGuid();
        Assert.Equal("last_owner", (await owner.Api(HttpMethod.Post, $"/v1/shop/people/{self}/disable")).Expect(409).Code);
    }

    [Fact]
    public async Task Guessing_a_password_is_stopped_where_it_happens_and_changing_it_ends_other_sessions()
    {
        using var owner = new Browser(system.ApiUrl);
        (await owner.Api(HttpMethod.Post, "/v1/setup", Setup())).Expect(204);
        using var elsewhere = await SignedInAsync();
        var self = (await owner.Api(HttpMethod.Get, "/v1/shop/people")).Json[0].GetProperty("id").GetGuid();
        (await owner.Api(HttpMethod.Post, $"/v1/shop/people/{self}/password", new { password = "a much better one", your_password = "wrong" })).Expect(403);
        (await owner.Api(HttpMethod.Post, $"/v1/shop/people/{self}/password", new { password = "a much better one", your_password = Password })).Expect(204);
        (await elsewhere.Api(HttpMethod.Get, "/v1/shop")).Expect(401);
        (await owner.Api(HttpMethod.Get, "/v1/shop")).Expect(200);

        // A name that exists and one that does not are answered alike, to the last word.
        using var thief = new Browser(system.ApiUrl) { Address = "198.51.100.7" };
        Task<ApiResult> Try(Browser from, string login, string password) => from.Api(HttpMethod.Post, "/v1/session/shop", new { login, password });
        for (var i = 0; i < 6; i++)
        {
            var (real, made) = (await Try(thief, "somchai", $"guess {i}"), await Try(thief, "nobody", $"guess {i}"));
            Assert.Equal((i < 5 ? 401 : 429, real.Code, real.Text("detail")), ((int)made.Status, made.Code, made.Text("detail")));
            real.Expect(i < 5 ? 401 : 429);
        }
        // Now even the right one has to wait there. The owner, who is somewhere else, notices nothing.
        Assert.Equal("too_many_tries", (await Try(thief, "somchai", "a much better one")).Expect(429).Code);
        using var home = new Browser(system.ApiUrl) { Address = "203.0.113.20" };
        (await Try(home, "somchai", "a much better one")).Expect(204);
        Assert.Equal(5, await system.ScalarAsync("select count(*) from ops.audit where action = 'shop.sign_in' and outcome = 'DENIED'"));

        (await owner.Api(HttpMethod.Post, "/v1/session/end", new { }, site: "cross-site")).Expect(403);
        (await owner.Api(HttpMethod.Post, "/v1/session/end", new { })).Expect(200);
        (await owner.Api(HttpMethod.Get, "/v1/shop")).Expect(401);
    }

    [Fact]
    public async Task Whoever_finds_a_till_open_can_neither_take_the_shop_over_nor_its_transfers()
    {
        using var till = new Browser(system.ApiUrl);
        (await till.Api(HttpMethod.Post, "/v1/setup", Setup())).Expect(204);
        object Person(string login, string role, string? yours) => new { name = login, login, password = "a password of their own", role, your_password = yours };
        Assert.Equal("own_password_needed", (await till.Api(HttpMethod.Post, "/v1/shop/people", Person("thief", "merchant", null))).Expect(403).Code);
        Assert.Equal("wrong_own_password", (await till.Api(HttpMethod.Post, "/v1/shop/people", Person("thief", "merchant", "guess"))).Expect(403).Code);
        var partner = (await till.Api(HttpMethod.Post, "/v1/shop/people", Person("partner", "merchant", Password))).Expect(201).Id;
        var cashier = (await till.Api(HttpMethod.Post, "/v1/shop/people", Person("nok", "cashier", null))).Expect(201).Id;

        // A cashier's password is given out all the time. That of somebody who may do everything is not.
        (await till.Api(HttpMethod.Post, $"/v1/shop/people/{cashier}/password", new { password = "till number two" })).Expect(204);
        Assert.Equal("own_password_needed", (await till.Api(HttpMethod.Post, $"/v1/shop/people/{partner}/password", new { password = "now it is mine" })).Expect(403).Code);
        (await till.Api(HttpMethod.Post, $"/v1/shop/people/{partner}/disable")).Expect(204); // Locking out has to be quick, letting in does not.
        Assert.Equal("own_password_needed", (await till.Api(HttpMethod.Post, $"/v1/shop/people/{partner}/enable")).Expect(403).Code);
        (await till.Api(HttpMethod.Post, $"/v1/shop/people/{partner}/enable", new { your_password = Password })).Expect(204);

        object Shop(string name, string promptpay, string? yours = null) => new { name, category = "noodles", promptpay_id = promptpay, address = (string?)null, phone = (string?)null, tax_id = (string?)null, receipt_note = (string?)null, your_password = yours };
        (await till.Api(HttpMethod.Put, "/v1/shop", Shop("New name", "0812345678"))).Expect(200);
        Assert.Equal("own_password_needed", (await till.Api(HttpMethod.Put, "/v1/shop", Shop("New name", "0899999999"))).Expect(403).Code);
        Assert.Equal("0899999999", (await till.Api(HttpMethod.Put, "/v1/shop", Shop("New name", "0899999999", Password))).Expect(200).Text("promptpay_id"));

        Assert.Equal("own_password_needed", (await till.Api(HttpMethod.Post, "/v1/merchant/api-keys/rotate")).Expect(403).Code);
        var server = system.User((await till.Api(HttpMethod.Post, "/v1/merchant/api-keys/rotate", new { your_password = Password })).Expect(200).Text("token"));
        // A key has no password. And without a provider it cannot start a payment that nobody would ever finish.
        (await server.SendAsync(HttpMethod.Put, "/v1/shop", Shop("From the server", "0812345678"))).Expect(200);
        Assert.Equal("cards_off", (await server.Post("/v1/payment-intents", new { reference = "order", amount_minor = 100, currency = "THB" })).Expect(409).Code);

        // Guessing here is counted like guessing at the door.
        for (var i = 0; i < 5; i++) (await till.Api(HttpMethod.Post, "/v1/shop/people", Person("thief", "merchant", $"guess {i}"))).Expect(403);
        Assert.Equal("too_many_tries", (await till.Api(HttpMethod.Post, "/v1/shop/people", Person("thief", "merchant", Password))).Expect(429).Code);
    }

    [Fact]
    public async Task One_stranger_cannot_keep_everybody_else_from_signing_in()
    {
        await using var server = new OwnComputer(signUp: false, signIns: 5);
        await server.InitializeAsync();
        using var owner = new Browser(server.ApiUrl) { Address = "203.0.113.20" };
        (await owner.Api(HttpMethod.Post, "/v1/setup", Setup())).Expect(204);
        using var stranger = new Browser(server.ApiUrl) { Address = "198.51.100.7" };
        (await stranger.Api(HttpMethod.Post, "/v1/session/shop", new { login = "x", password = new string('x', 20_000) })).Expect(413);
        var tries = await Task.WhenAll(Enumerable.Range(0, 30).Select(i => stranger.Api(HttpMethod.Post, "/v1/session/shop", new { login = $"name{i}", password = "x" })));
        Assert.InRange(tries.Count(r => (int)r.Status == 401), 3, 5);
        Assert.All(tries.Where(r => (int)r.Status != 401), r => { Assert.Equal("rate_limited", r.Expect(429).Code); Assert.InRange(int.Parse(r.Headers.GetValues("Retry-After").Single(), System.Globalization.CultureInfo.InvariantCulture), 2, 60); });
        using var home = new Browser(server.ApiUrl) { Address = "203.0.113.20" };
        (await home.Api(HttpMethod.Post, "/v1/session/shop", new { login = "somchai", password = Password })).Expect(204);
    }

    [Fact]
    public async Task Where_shops_may_sign_up_by_themselves_each_sees_only_its_own_and_there_is_a_limit()
    {
        await using var shared = new OwnComputer(signUp: true);
        await shared.InitializeAsync();
        var shops = new List<Browser>();
        for (var i = 0; i < 3; i++)
        {
            var b = new Browser(shared.ApiUrl);
            (await b.Api(HttpMethod.Post, "/v1/setup", Setup($"owner{i}"))).Expect(204);
            (await Sell(b)).Expect(201);
            shops.Add(b);
        }
        foreach (var b in shops) Assert.Equal(1, (await b.Api(HttpMethod.Get, "/v1/shop/sales")).Json.GetProperty("items").GetArrayLength());
        using var fourth = new Browser(shared.ApiUrl);
        Assert.Equal("too_many_shops", (await fourth.Api(HttpMethod.Post, "/v1/setup", Setup("owner3"))).Expect(429).Code);
        shops.ForEach(b => b.Dispose());
    }

    [Fact]
    public async Task On_the_internet_only_the_one_with_the_code_opens_the_first_shop()
    {
        const string Code = "s3tup-aaaa-bbbb-cccc-dddd-06";
        await using var server = new OwnComputer(signUp: false, setupCode: Code);
        await server.InitializeAsync();
        static object With(string? code) => new { shop_name = "Stall", category = "fruit", owner_name = "Noi", login = "noi", password = Password, code };
        using var browser = new Browser(server.ApiUrl);
        Assert.Equal("wrong_code", (await browser.Api(HttpMethod.Post, "/v1/setup", With(null))).Expect(403).Code);
        Assert.Equal("wrong_code", (await browser.Api(HttpMethod.Post, "/v1/setup", With("guess"))).Expect(403).Code);
        Assert.True(await NeedsSetup(browser));
        (await browser.Api(HttpMethod.Post, "/v1/setup", With(Code))).Expect(204);
    }
}
