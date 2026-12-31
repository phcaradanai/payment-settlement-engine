using System.Net;
using Pse.Tests.TestKit;

namespace Pse.Tests.Integration;

/// <summary>The API as it runs behind a proxy that ends TLS.</summary>
public sealed class DeploymentTests(DeploymentTests.BehindProxy system) : IClassFixture<DeploymentTests.BehindProxy>
{
    public sealed class BehindProxy : PseSystem
    {
        protected override bool RunWorker => false;
        protected override Dictionary<string, string?> Extra => new()
        {
            ["Http:TrustedProxies:0"] = "127.0.0.1/32", ["Http:RequireHttps"] = "true", ["Provider:Sandbox"] = "false", ["RateLimit:PerAddress"] = "5", ["AllowedHosts"] = "127.0.0.1",
        };
    }

    private async Task<HttpResponseMessage> SendAsync(string path, string? proto = "https", string client = "198.51.100.1", HttpMethod? method = null, string? host = null, object? body = null)
    {
        using var http = new HttpClient();
        using var request = new HttpRequestMessage(method ?? HttpMethod.Get, system.ApiUrl + path);
        if (proto is not null) request.Headers.Add("X-Forwarded-Proto", proto);
        request.Headers.Add("X-Forwarded-For", client);
        request.Headers.Add("Authorization", $"Bearer {system.Merchant.Token}");
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        if (host is not null) request.Headers.Host = host;
        if (body is not null) request.Content = new StringContent(Shared.Json.Write(body), System.Text.Encoding.UTF8, "application/json");
        return await http.SendAsync(request);
    }

    [Fact]
    public async Task Requests_without_tls_are_refused_and_not_redirected()
    {
        foreach (var proto in new[] { null, "http" })
        {
            using var refused = await SendAsync("/v1/me", proto, "198.51.100.2");
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.Contains("https_required", await refused.Content.ReadAsStringAsync());
            Assert.False(refused.Headers.Contains("Strict-Transport-Security"));
        }
        using var health = await SendAsync("/health/ready", null);
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        using var good = await SendAsync("/v1/me", client: "198.51.100.3");
        Assert.Equal(HttpStatusCode.OK, good.StatusCode);
        Assert.Contains("max-age=31536000", good.Headers.GetValues("Strict-Transport-Security").Single());
        using var stranger = await SendAsync("/v1/me", client: "198.51.100.4", host: "evil.test");
        Assert.Equal(HttpStatusCode.BadRequest, stranger.StatusCode);
    }

    [Fact]
    public async Task A_copy_that_is_newer_than_the_tables_gets_no_traffic()
    {
        var newest = await system.Db.Owner.SingleOrDefaultAsync<string>("select max(name) from public.schema_migration");
        await system.Db.Owner.ExecuteAsync("update public.schema_migration set name = 'later' where name = @newest", new { newest });
        try
        {
            await AnswersAsync(HttpStatusCode.ServiceUnavailable);
        }
        finally { await system.Db.Owner.ExecuteAsync("update public.schema_migration set name = @newest where name = 'later'", new { newest }); }
        await AnswersAsync(HttpStatusCode.OK);

        // Everyone who asks within a second gets the same answer, so that strangers cannot keep the database busy with this question.
        async Task AnswersAsync(HttpStatusCode expected) => await PseSystem.WaitAsync($"the answer {expected}", async () => { using var r = await SendAsync("/health/ready", client: "198.51.100.70"); return r.StatusCode == expected; }, seconds: 3);
    }

    /// <summary>Everyone comes from the address of the proxy. If that were the one that counts, one caller could use up the limit of all.</summary>
    [Fact]
    public async Task The_address_limit_counts_the_caller_and_not_the_proxy_and_cannot_be_escaped_with_an_invented_address()
    {
        async Task<int> RefusedAsync(Func<int, string> client)
        {
            var answers = await Task.WhenAll(Enumerable.Range(0, 30).Select(async i => { using var r = await SendAsync("/v1/me", client: client(i)); return r.StatusCode; }));
            return answers.Count(a => a == HttpStatusCode.TooManyRequests);
        }
        Assert.InRange(await RefusedAsync(_ => "198.51.100.50"), 10, 25);
        using (var other = await SendAsync("/v1/me", client: "198.51.100.51")) Assert.Equal(HttpStatusCode.OK, other.StatusCode);
        // The proxy appends the real address. What the caller wrote in front of it does not count.
        Assert.InRange(await RefusedAsync(i => $"203.0.113.{i}, 198.51.100.52"), 10, 25);
        // Every IPv6 customer has more addresses than there are requests to count, all with the same first half.
        Assert.InRange(await RefusedAsync(i => $"2001:db8:0:1:{i:x}::1"), 10, 25);
        using (var neighbour = await SendAsync("/v1/me", client: "2001:db8:0:2::1")) Assert.Equal(HttpStatusCode.OK, neighbour.StatusCode);
    }

    [Fact]
    public async Task Nobody_can_ask_a_real_provider_to_fail()
    {
        var order = new { reference = "order", amount_minor = 10_000, currency = "THB", sandbox_scenario = "capture:lost" };
        using var refused = await SendAsync("/v1/payment-intents", client: "198.51.100.60", method: HttpMethod.Post, body: order);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains("sandbox_only", await refused.Content.ReadAsStringAsync());
        using var accepted = await SendAsync("/v1/payment-intents", client: "198.51.100.61", method: HttpMethod.Post, body: new { reference = "order", amount_minor = 10_000, currency = "THB" });
        Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
    }
}
