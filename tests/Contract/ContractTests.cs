using System.Text.Json;
using System.Text.Json.Nodes;
using Pse.Payments;
using Pse.Reconciliation;
using Pse.Tests.TestKit;

namespace Pse.Tests.Contract;

/// <summary>What others build against: our API description, our events, and the provider behaviour that our recovery relies on.</summary>
public sealed class ContractTests(PseSystem system) : IClassFixture<PseSystem>
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    [Fact]
    public async Task The_committed_OpenAPI_file_describes_the_running_API()
    {
        var node = JsonNode.Parse((await system.Anonymous.Get("/openapi/v1.json")).Expect(200).Raw)!.AsObject();
        node.Remove("servers"); // the test's own port
        var path = Path.Combine(RepositoryRoot(), "contracts", "openapi.json");
        var current = node.ToJsonString(Indented).ReplaceLineEndings("\n") + "\n";
        if (Environment.GetEnvironmentVariable("PSE_UPDATE_CONTRACTS") == "1") await File.WriteAllTextAsync(path, current);
        Assert.True((await File.ReadAllTextAsync(path)).ReplaceLineEndings("\n") == current, "The API changed. Review the change, then run the tests with PSE_UPDATE_CONTRACTS=1 to update contracts/openapi.json.");
    }

    [Fact]
    public void The_OpenAPI_file_covers_every_v1_route_and_none_of_the_sandbox_helpers()
    {
        var paths = JsonNode.Parse(File.ReadAllText(Path.Combine(RepositoryRoot(), "contracts", "openapi.json")))!["paths"]!.AsObject().Select(p => p.Key).ToArray();
        Assert.Contains("/v1/payment-intents/{id}/capture", paths);
        Assert.Contains("/v1/webhooks/mock", paths);
        Assert.Contains("/v1/admin/reconciliation/import", paths);
        Assert.DoesNotContain(paths, p => p.StartsWith("/v1/sandbox", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("CreateIntentRequest", "reference", "amount_minor", "currency")]
    [InlineData("CaptureRequest")]
    [InlineData("RefundRequest")]
    [InlineData("CreateSettlementRequest", "merchant_id")]
    [InlineData("ApproveRequest", "expected_amount_minor")]
    [InlineData("ImportRequest", "source", "csv", "coverage_through")]
    [InlineData("AdjustmentRequest", "postings", "reason")]
    [InlineData("CreateMerchantRequest", "name", "fee_bps")]
    [InlineData("RotateRequest")]
    [InlineData("WebhookUrlRequest", "url")]
    [InlineData("CreateSaleRequest", "lines", "method", "total_minor")]
    [InlineData("SetupRequest", "shop_name", "category", "owner_name", "login", "password")]
    [InlineData("SignInRequest", "login", "password")]
    [InlineData("PersonRequest", "name", "login", "password", "role")]
    [InlineData("PasswordRequest", "password")]
    [InlineData("ProductRequest", "name", "price_minor")]
    [InlineData("OpenDrawerRequest", "opening_minor")]
    [InlineData("CloseDrawerRequest", "counted_minor")]
    public void The_OpenAPI_file_requires_exactly_what_the_API_requires(string request, params string[] fields)
    {
        var schema = JsonNode.Parse(File.ReadAllText(Path.Combine(RepositoryRoot(), "contracts", "openapi.json")))!["components"]!["schemas"]![request]!;
        Assert.Equal(fields, schema["required"]?.AsArray().Select(f => (string)f!) ?? []);
    }

    [Fact]
    public void The_sample_statement_in_fixtures_is_importable_and_fits_its_answer_key()
    {
        var folder = Path.Combine(RepositoryRoot(), "fixtures");
        var inFile = StatementCsv.Parse(File.ReadAllBytes(Path.Combine(folder, "statement.csv"))).Select(l => l.ProviderRef).ToHashSet();
        var key = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "expected-cases.json")))!.AsArray().Select(c => (Ref: (string)c!["provider_ref"]!, Kind: (string)c["case_kind"]!)).ToList();
        Assert.True(key.Select(c => c.Kind).Distinct().Count() >= 6, "the sample should show most kinds of case");
        Assert.All(key, c => Assert.True(inFile.Contains(c.Ref) == (c.Kind != "MISSING_PROVIDER"), $"{c.Kind} {c.Ref}"));
    }

    [Fact]
    public async Task The_provider_performs_an_external_id_once_and_repeats_the_same_answer()
    {
        var client = Client();
        var attempt = NewAttempt(5_000);
        var first = Known(await client.SubmitAsync(attempt));
        var second = Known(await client.SubmitAsync(attempt));
        Assert.Equal(first, second);
        Assert.Equal(first, Known(await client.LookupAsync(attempt.ExternalId)));
        Assert.Equal(("SUCCEEDED", 5_000L, "THB"), (first.Status, first.AmountMinor, first.Currency));
        Assert.Single(await system.ProviderOperationsAsync(attempt.IntentId!.Value, "AUTHORIZE"));
    }

    [Fact]
    public async Task The_provider_refuses_an_external_id_with_other_details_and_that_is_never_read_as_a_decline()
    {
        var client = Client();
        var attempt = NewAttempt(5_000);
        Known(await client.SubmitAsync(attempt));
        var changed = NewAttempt(6_000, attempt.ExternalId);
        Assert.Equal("http_409", Assert.IsType<ProviderReply.Unknown>(await client.SubmitAsync(changed)).Error);
        Assert.Equal(5_000, Known(await client.LookupAsync(attempt.ExternalId)).AmountMinor);
    }

    [Fact]
    public async Task Only_a_lookup_can_say_that_an_operation_does_not_exist() =>
        Assert.IsType<ProviderReply.NotFound>(await Client().LookupAsync("never-sent"));

    [Fact]
    public async Task A_wrong_provider_key_leaves_the_outcome_unknown() =>
        Assert.Equal("http_401", Assert.IsType<ProviderReply.Unknown>(await Client("wrong-provider-key-0001").SubmitAsync(NewAttempt(5_000))).Error);

    [Fact]
    public async Task A_provider_statement_is_accepted_by_the_importer_as_it_is()
    {
        await system.Merchant.CapturedAsync();
        var statement = await system.CutStatementAsync();
        var bytes = System.Text.Encoding.UTF8.GetBytes(statement.Csv);
        var lines = StatementCsv.Parse(bytes);
        Assert.Equal(statement.Lines, lines.Count);
        Assert.Equal(statement.Csv, StatementCsv.Write(lines));
    }

    [Fact]
    public async Task Events_carry_the_documented_fields()
    {
        var (_, user) = await system.NewMerchantAsync("contract", 300, "/sink/contract");
        var id = await user.CapturedAsync();
        (await user.Refund(id, 1_000)).Expect(200);
        await PseSystem.WaitAsync("three events", async () => (await system.SinkAsync("contract")).Length >= 3);
        var expected = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(RepositoryRoot(), "contracts", "events.json")))!.AsObject();
        foreach (var row in await system.SinkAsync("contract"))
        {
            var body = JsonDocument.Parse(row.GetProperty("body").GetString()!).RootElement;
            Assert.Equal(["created_at", "data", "event_id", "type"], body.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
            var fields = body.GetProperty("data").EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray();
            var documented = expected[body.GetProperty("type").GetString()!]!["data"]!.AsArray().Select(f => f!.GetValue<string>()).Order(StringComparer.Ordinal).ToArray();
            Assert.Equal(documented, fields);
        }
    }

    private HttpProviderClient Client(string key = PseSystem.ProviderKey) => new(new HttpClient(), new ProviderOptions { BaseUrl = system.ProviderUrl, ApiKey = key, TimeoutMs = 5000 });
    private static ProviderOutcome Known(ProviderReply reply) => Assert.IsType<ProviderReply.Known>(reply).Outcome;
    private static Attempt NewAttempt(long amount, string? externalId = null) => new()
    {
        Id = Guid.CreateVersion7(), Operation = "AUTHORIZE", ExternalId = externalId ?? $"contract-{Guid.NewGuid():N}", IntentId = Guid.CreateVersion7(), AmountMinor = amount, Currency = "THB", Scenario = "authorize:no_webhook",
    };

    private static string RepositoryRoot()
    {
        for (var d = new DirectoryInfo(Environment.CurrentDirectory); d is not null; d = d.Parent) if (File.Exists(Path.Combine(d.FullName, "PaymentSettlementEngine.slnx"))) return d.FullName;
        return "/work";
    }
}
