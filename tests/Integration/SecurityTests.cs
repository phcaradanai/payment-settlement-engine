using System.Net;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Pse.Api;
using Pse.Shared;
using Pse.Tests.TestKit;

namespace Pse.Tests.Integration;

public sealed class SecurityTests(PseSystem system) : IClassFixture<PseSystem>
{
    [Fact]
    public void Every_endpoint_under_v1_declares_who_may_use_it()
    {
        var endpoints = system.Api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().Where(e => e.RoutePattern.RawText!.StartsWith("/v1", StringComparison.Ordinal)).ToList();
        Assert.True(endpoints.Count > 35);
        Assert.All(endpoints, e => Assert.True(e.Metadata.GetMetadata<RequiredRoles>() is not null || e.Metadata.GetMetadata<OpenEndpoint>() is not null, $"{e.DisplayName} has no access rule"));
        // Customers have no account. They see pictures of products, and a receipt whose address they were given.
        Assert.Equal(["/v1/photos/{id:guid}", "/v1/receipts/{token}", "/v1/receipts/{token}/pay", "/v1/session/end", "/v1/session/options", "/v1/session/shop", "/v1/session/start", "/v1/setup", "/v1/webhooks/mock"],
            endpoints.Where(e => e.Metadata.GetMetadata<OpenEndpoint>() is not null).Select(e => e.RoutePattern.RawText).Order());
    }

    [Theory]
    [InlineData("")]
    [InlineData("nonsense")]
    [InlineData("pse_000000000000_0000")]
    public async Task Bad_credentials_are_refused(string token) => Assert.Equal("unauthenticated", (await system.User(token).Get("/v1/payment-intents")).Expect(401).Code);

    /// <summary>Fault matrix: "API key revoked / cross-tenant access".</summary>
    [Fact]
    public async Task A_revoked_key_stops_working_at_once_and_its_use_is_audited()
    {
        var (id, user) = await system.NewMerchantAsync("leaked", 300);
        (await user.Get("/v1/payment-intents")).Expect(200);
        var key = (await system.Operator.Get($"/v1/admin/merchants/{id}/api-keys")).Expect(200).Json[0];
        Assert.DoesNotContain("secret", key.ToString(), StringComparison.OrdinalIgnoreCase);
        (await system.Operator.Post($"/v1/admin/api-keys/{key.GetProperty("id")}/revoke", new { reason = "leaked in a log" })).Expect(204);
        // The audit trail is kept for good, so a client that never stops trying must not fill it.
        foreach (var r in await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => user.Get("/v1/payment-intents")))) r.Expect(401);
        Assert.Equal(1, await system.ScalarAsync("select count(*) from ops.audit where action = 'auth.key_rejected' and reason = 'revoked' and merchant_id = @id", new { id }));
    }

    [Fact]
    public async Task Rotation_issues_a_new_key_and_expires_the_old_one()
    {
        var (_, user) = await system.NewMerchantAsync("rotating", 300);
        var fresh = system.User((await user.Post("/v1/merchant/api-keys/rotate", new { overlap_minutes = 60 })).Expect(200).Text("token"));
        (await user.Get("/v1/payment-intents")).Expect(200);
        var last = system.User((await fresh.Post("/v1/merchant/api-keys/rotate", new { overlap_minutes = 0 })).Expect(200).Text("token"));
        (await user.Get("/v1/payment-intents")).Expect(401);
        (await fresh.Get("/v1/payment-intents")).Expect(401);
        (await last.Get("/v1/payment-intents")).Expect(200);
    }

    [Fact]
    public async Task Another_merchants_payment_does_not_exist_for_you()
    {
        var id = await system.Merchant.CapturedAsync();
        Assert.Equal((await system.OtherMerchant.Get($"/v1/payment-intents/{Guid.NewGuid()}")).Expect(404).Text("detail"), (await system.OtherMerchant.Get($"/v1/payment-intents/{id}")).Expect(404).Text("detail"));
        foreach (var action in new[] { "authorize", "capture", "void", "refunds" }) (await system.OtherMerchant.Post($"/v1/payment-intents/{id}/{action}")).Expect(404);
        Assert.DoesNotContain(id.ToString(), (await system.OtherMerchant.Get("/v1/payment-intents")).Raw, StringComparison.Ordinal);
        Assert.Equal(1, await system.ScalarAsync("select count(*) from ops.audit where action = 'auth.cross_tenant' and outcome = 'DENIED' and merchant_id = @OtherMerchantId", new { system.OtherMerchantId }));
    }

    [Fact]
    public async Task Roles_are_enforced_and_denials_audited()
    {
        (await system.Merchant.Get("/v1/admin/ledger/accounts")).Expect(403);
        (await system.Operator.Get("/v1/payment-intents")).Expect(403);
        (await system.Auditor.Post("/v1/admin/settlements", new { merchant_id = system.MerchantId })).Expect(403);
        (await system.Approver.Post("/v1/admin/settlements", new { merchant_id = system.MerchantId })).Expect(403);
        Assert.True(await system.ScalarAsync("select count(*) from ops.audit where action = 'auth.role_denied'") >= 4);
    }

    [Fact]
    public async Task A_key_says_who_it_belongs_to_without_leaving_a_denial_behind()
    {
        var (id, user) = await system.NewMerchantAsync("who am I", 300);
        var me = (await user.Get("/v1/me")).Expect(200);
        Assert.Equal(("who am I", "merchant", id.ToString()), (me.Text("name"), me.Text("role"), me.Text("merchant_id")));
        foreach (var (staff, role) in new[] { (system.Operator, "operator"), (system.Approver, "approver"), (system.Auditor, "auditor") })
            Assert.Equal(role, (await staff.Get("/v1/me")).Expect(200).Text("role"));
        (await system.Anonymous.Get("/v1/me")).Expect(401);
        Assert.Equal(0, await system.ScalarAsync("select count(*) from ops.audit where merchant_id = @id and outcome = 'DENIED'", new { id }));
    }

    /// <summary>Without this rule a missing number counts as 0: a merchant without a fee, a statement that covers nothing.</summary>
    [Theory]
    [InlineData("/v1/admin/merchants", "{\"name\":\"no fee given\"}", "is missing 'fee_bps'")]
    [InlineData("/v1/admin/reconciliation/import", "{\"source\":\"mock\",\"csv\":\"\"}", "is missing 'coverage_through'")]
    [InlineData("/v1/admin/settlements", "{}", "is missing 'merchant_id'")]
    [InlineData("/v1/admin/merchants", "{\"name\":\"typo\",\"fee_bps\":300,\"webhok_url\":null}", "unknown field 'webhok_url'")]
    [InlineData("/v1/admin/merchants", "{\"name\":\"text\",\"fee_bps\":\"300\"}", "wrong value at $.fee_bps")]
    [InlineData("/v1/admin/merchants", "{\"name\":", "not valid JSON")]
    public async Task A_missing_unknown_or_wrong_field_is_refused_by_name(string path, string body, string expected)
    {
        var r = (await system.Operator.SendAsync(HttpMethod.Post, path, body)).Expect(400);
        Assert.Equal("invalid_request", r.Code);
        Assert.Contains(expected, r.Text("detail"), StringComparison.Ordinal);
        Assert.DoesNotContain("Pse.", r.Raw, StringComparison.Ordinal);
        Assert.Equal(0, await system.ScalarAsync("select count(*) from pay.merchant where name in ('no fee given', 'typo', 'text')"));
    }

    [Fact]
    public async Task An_empty_body_does_not_remove_a_notification_address_but_an_explicit_null_does()
    {
        var (id, user) = await system.NewMerchantAsync("keeps its address", 300, "/sink/keeps");
        (await user.SendAsync(HttpMethod.Put, "/v1/merchant/webhook", "{}")).Expect(400);
        Assert.Equal(1, await system.ScalarAsync("select count(*) from pay.merchant where id = @id and webhook_url is not null", new { id }));
        (await user.SendAsync(HttpMethod.Put, "/v1/merchant/webhook", "{\"url\":null}")).Expect(204);
        Assert.Equal(0, await system.ScalarAsync("select count(*) from pay.merchant where id = @id and webhook_url is not null", new { id }));
    }

    [Theory]
    [InlineData("http://169.254.169.254/latest/meta-data")]
    [InlineData("http://localhost:5432/")]
    [InlineData("https://example.com/hook")]
    [InlineData("file:///etc/passwd")]
    [InlineData("not a url")]
    public async Task Notification_destinations_must_be_allowlisted(string url) =>
        Assert.Equal("webhook_destination_not_allowed", (await system.Merchant.SendAsync(HttpMethod.Put, "/v1/merchant/webhook", new { url })).Expect(422).Code);

    [Fact]
    public async Task An_allowlisted_host_with_embedded_credentials_is_refused() =>
        (await system.Merchant.SendAsync(HttpMethod.Put, "/v1/merchant/webhook", new { url = system.ProviderUrl.Replace("http://", "http://user:pass@", StringComparison.Ordinal) })).Expect(422);

    [Fact]
    public async Task No_secret_is_stored_in_a_usable_form()
    {
        var secret = (await system.Merchant.Get("/v1/merchant/webhook")).Expect(200).Text("secret");
        Assert.Equal(Signatures.DeriveMerchantSecret(PseSystem.MasterSecret, system.MerchantId, 1), secret);
        Assert.Equal(0, await system.ScalarAsync("select count(*) from pay.merchant m where m::text like '%whsec%'"));
        Assert.Equal(0, await system.ScalarAsync("select count(*) from pay.api_key where length(secret_hash) <> 32"));
    }

    [Fact]
    public async Task The_sandbox_helpers_do_not_exist_unless_enabled() => (await system.Anonymous.Get("/v1/sandbox/personas")).Expect(404);

    [Fact]
    public async Task Errors_carry_a_request_id_and_no_internals()
    {
        var r = (await system.Merchant.Get($"/v1/payment-intents/{Guid.NewGuid()}")).Expect(404);
        Assert.Equal(r.Headers.GetValues("X-Request-Id").Single(), r.Text("request_id"));
        Assert.DoesNotContain("Exception", r.Raw, StringComparison.Ordinal);
    }
}

public sealed class RateLimitTests : IAsyncLifetime
{
    private sealed class Limited : PseSystem { protected override Dictionary<string, string?> Extra => new() { ["RateLimit:PerSecond"] = "5", ["RateLimit:PerAddress"] = "50" }; }
    private readonly PseSystem system = new Limited();
    public Task InitializeAsync() => system.InitializeAsync();
    public Task DisposeAsync() => system.DisposeAsync();

    [Fact]
    public async Task One_noisy_merchant_is_slowed_down_and_others_are_not()
    {
        var results = await Task.WhenAll(Enumerable.Range(0, 60).Select(_ => system.Merchant.Get("/v1/payment-intents")));
        var limited = results.Where(r => r.Status == HttpStatusCode.TooManyRequests).ToList();
        Assert.True(limited.Count >= 30, $"only {limited.Count} were limited");
        Assert.All(limited, r => { Assert.Equal("rate_limited", r.Code); Assert.True(r.Headers.Contains("Retry-After")); });
        (await system.OtherMerchant.Get("/v1/payment-intents")).Expect(200);
    }

    [Fact]
    public async Task A_stranger_can_neither_use_up_a_merchants_budget_nor_guess_keys_without_limit()
    {
        // The prefix is the public part of the key. Knowing it must not be enough to lock its owner out.
        var prefix = system.Merchant.Token.Split('_')[1];
        var guesses = await Task.WhenAll(Enumerable.Range(0, 40).Select(i => system.User($"pse_{prefix}_{i}").Get("/v1/payment-intents")));
        Assert.All(guesses, g => g.Expect(401));
        (await system.Merchant.Get("/v1/payment-intents")).Expect(200);

        // A new invented prefix for every guess does not escape the limit either.
        var more = await Task.WhenAll(Enumerable.Range(0, 300).Select(i => system.User($"pse_{i:x12}_x").Get("/v1/payment-intents")));
        Assert.Contains(more, g => g.Status == HttpStatusCode.TooManyRequests);
        Assert.All(more, g => Assert.Contains(g.Status, new[] { HttpStatusCode.Unauthorized, HttpStatusCode.TooManyRequests }));
    }
}
