using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Pse.Payments;
using Pse.Shared;
using Pse.Tests.TestKit;
using Pse.Worker;

namespace Pse.Tests.Integration;

/// <summary>ADR 0010: merchants name their own receivers on the public internet.</summary>
public sealed class ReceiverTests : IAsyncLifetime
{
    /// <summary>The worker is off, so that each test sends with its own idea of what a name means.</summary>
    private sealed class PublicHosts : PseSystem
    {
        protected override bool RunWorker => false;
        protected override Dictionary<string, string?> Extra => new() { ["Notifications:AllowPublicHosts"] = "true" };
    }
    private readonly PseSystem system = new PublicHosts();
    public Task InitializeAsync() => system.InitializeAsync();
    public Task DisposeAsync() => system.DisposeAsync();

    private NotificationSender Sender(NotificationOptions options, bool everythingIsPublic, params string[] addresses) =>
        new(system.Db.App, options, NullLogger<NotificationSender>.Instance, (_, _) => Task.FromResult(addresses.Select(IPAddress.Parse).ToArray()), a => everythingIsPublic || PublicInternet.Contains(a));
    private static NotificationOptions Options(params string[] listed) => new() { AllowPublicHosts = true, AllowedHosts = listed, MasterSecret = PseSystem.MasterSecret, MaxTries = 3, BaseDelayMs = 1 };
    private Task<(string Status, string? Error, int? Code)> LastAsync(ApiUser user) => Task.Run(async () =>
    {
        var d = (await user.Get("/v1/merchant/webhook/deliveries")).Expect(200).Json[0];
        return (d.GetProperty("status").GetString()!, d.GetProperty("last_error").GetString(), d.GetProperty("last_status").ValueKind == System.Text.Json.JsonValueKind.Null ? (int?)null : d.GetProperty("last_status").GetInt32());
    });

    [Fact]
    public async Task A_public_name_that_leads_into_our_network_is_never_connected_to()
    {
        Assert.Equal("no_webhook_url", (await system.Merchant.Post("/v1/merchant/webhook/test")).Expect(409).Code);
        Assert.Equal("webhook_destination_not_allowed", (await system.Merchant.SendAsync(HttpMethod.Put, "/v1/merchant/webhook", new { url = "https://169.254.169.254/latest" })).Expect(422).Code);
        (await system.Merchant.SendAsync(HttpMethod.Put, "/v1/merchant/webhook", new { url = "https://hooks.shop.co.th/pse" })).Expect(204);
        foreach (var addresses in new[] { new[] { "127.0.0.1" }, ["169.254.169.254"], ["8.8.8.8", "10.0.0.5"], [] })
        {
            (await system.Merchant.Post("/v1/merchant/webhook/test")).Expect(202);
            using var sender = Sender(Options(), false, addresses);
            Assert.Equal(1, await sender.SendDueAsync(10, default));
            // The same as for a name that does not exist, or a merchant could ask us which names our own network knows.
            Assert.Equal(("PENDING", "connection_failed", null), await LastAsync(system.Merchant));
            await system.Db.Owner.ExecuteAsync("update ops.notification_delivery set status = 'DEAD'");
        }
    }

    /// <summary>The name of the URL is what the certificate has to be for, although the connection goes to an address we looked up ourselves.</summary>
    [Fact]
    public async Task The_receiver_has_to_prove_its_name_with_a_certificate_we_trust()
    {
        using var rsa = RSA.Create(2048);
        using var made = new CertificateRequest("CN=hooks.shop.co.th", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        using var certificate = X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null);
        using var listener = new TcpListener(IPAddress.Loopback, 443);
        listener.Start();
        string? asked = null;
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            await using var tls = new SslStream(client.GetStream());
            await Assert.ThrowsAnyAsync<Exception>(async () =>
            {
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificateSelectionCallback = (_, name) => { asked = name; return certificate; } });
                if (await tls.ReadAsync(new byte[1]) == 0) throw new AuthenticationException("closed without a request");
            });
        });
        (await system.Merchant.SendAsync(HttpMethod.Put, "/v1/merchant/webhook", new { url = "https://hooks.shop.co.th/pse" })).Expect(204);
        (await system.Merchant.Post("/v1/merchant/webhook/test")).Expect(202);
        using var sender = Sender(Options(), true, "127.0.0.1");
        await sender.SendDueAsync(10, default);
        await server.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("hooks.shop.co.th", asked);
        Assert.Equal(("PENDING", "connection_failed", null), await LastAsync(system.Merchant));
    }

    [Fact]
    public async Task A_new_signing_secret_overlaps_with_the_old_one()
    {
        var (id, user) = await system.NewMerchantAsync("rotating", 300, "/sink/rotating");
        var old = (await user.Get("/v1/merchant/webhook")).Expect(200);
        var now = (await user.Post("/v1/merchant/webhook/secret/rotate", new { overlap_minutes = 60 })).Expect(200);
        Assert.NotEqual(old.Text("secret"), now.Text("secret"));
        Assert.Equal((old.Text("secret"), 2), (now.Text("previous_secret"), now.Long("secret_version")));
        using var sender = Sender(Options(new Uri(system.ProviderUrl).Authority), false);
        async Task<SignatureResult[]> VerifiedAsync()
        {
            (await user.Post("/v1/merchant/webhook/test")).Expect(202);
            await sender.SendDueAsync(10, default);
            var row = (await system.SinkAsync("rotating"))[^1];
            return [.. new[] { old, now }.Select(s => Signatures.Verify(Encoding.UTF8.GetBytes(row.GetProperty("body").GetString()!), row.GetProperty("signature").GetString(), [s.Text("secret")], DateTimeOffset.UtcNow))];
        }
        Assert.Equal([SignatureResult.Valid, SignatureResult.Valid], await VerifiedAsync());
        await system.Db.Owner.ExecuteAsync("update pay.merchant set webhook_previous_until = now() where id = @id", new { id });
        Assert.Equal([SignatureResult.Mismatch, SignatureResult.Valid], await VerifiedAsync());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, (await user.Get("/v1/merchant/webhook")).Json.GetProperty("previous_secret").ValueKind);
        Assert.Equal("invalid_overlap", (await user.Post("/v1/merchant/webhook/secret/rotate", new { overlap_minutes = -1 })).Expect(422).Code);
        Assert.Empty((await system.OtherMerchant.Get("/v1/merchant/webhook/deliveries")).Expect(200).Json.EnumerateArray());
    }

    /// <summary>A receiver that accepts connections and never answers costs five seconds each time. The others must not wait behind it.</summary>
    [Fact]
    public async Task A_receiver_that_hangs_does_not_hold_up_the_others()
    {
        using var hanging = new TcpListener(IPAddress.Loopback, PseSystem.FreePort());
        hanging.Start(100);
        var (slow, slowUser) = await system.NewMerchantAsync("slow", 300);
        await system.Db.Owner.ExecuteAsync("update pay.merchant set webhook_url = @Url where id = @slow", new { slow, Url = $"http://{hanging.LocalEndpoint}/" });
        for (var i = 0; i < 10; i++) (await slowUser.Post("/v1/merchant/webhook/test")).Expect(202);
        Assert.Equal("too_many_tests", (await slowUser.Post("/v1/merchant/webhook/test")).Expect(429).Code);
        // Far more than fits into a round, and all of them older than what the others are waiting for.
        await system.Db.Owner.ExecuteAsync("""
            insert into ops.notification_delivery (id, event_id, merchant_id, event_type, payload, status, next_try_at)
            select gen_random_uuid(), gen_random_uuid(), @slow, 'payment.captured', '{}', 'PENDING', now() - interval '1 hour' from generate_series(1, 6000)
            """, new { slow });
        var (_, quick) = await system.NewMerchantAsync("quick", 300, "/sink/quick");
        (await quick.Post("/v1/merchant/webhook/test")).Expect(202);
        using var sender = Sender(Options(new Uri(system.ProviderUrl).Authority, hanging.LocalEndpoint.ToString()!), false);
        var round = sender.SendDueAsync(100, default);
        await PseSystem.WaitAsync("the quick receiver", async () => (await system.SinkAsync("quick")).Length == 1, seconds: 4);
        Assert.Equal(9, await round);
    }
}
