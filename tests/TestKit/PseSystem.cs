using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Pse.Payments;
using Pse.Settlement;
using Pse.Shared;

namespace Pse.Tests.TestKit;

public sealed record ApiResult(HttpStatusCode Status, string Raw, HttpResponseHeaders Headers)
{
    public JsonElement Json => JsonDocument.Parse(Raw).RootElement;
    public string Text(string property) => Json.GetProperty(property).ToString();
    public long Long(string property) => Json.GetProperty(property).GetInt64();
    public string Code => Text("code");
    public Guid Id => Json.GetProperty("id").GetGuid();
    public ApiResult Expect(int status) { Assert.True((int)Status == status, $"Expected {status}, got {(int)Status}: {Raw}"); return this; }
}

/// <summary>One credential's view of the API.</summary>
public sealed class ApiUser(HttpClient http, string baseUrl, string token)
{
    public string Token => token;

    public async Task<ApiResult> SendAsync(HttpMethod method, string path, object? body = null, string? key = null)
    {
        using var request = new HttpRequestMessage(method, baseUrl + path);
        if (token.Length > 0) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
        if (body is string raw) request.Content = new StringContent(raw, Encoding.UTF8, "application/json");
        else if (body is byte[] file) request.Content = new ByteArrayContent(file);
        else if (body is not null) request.Content = new StringContent(Json.Write(body), Encoding.UTF8, "application/json");
        using var response = await http.SendAsync(request);
        return new ApiResult(response.StatusCode, await response.Content.ReadAsStringAsync(), response.Headers);
    }
    public Task<ApiResult> Get(string path) => SendAsync(HttpMethod.Get, path);
    public Task<ApiResult> Post(string path, object? body = null, string? key = null) => SendAsync(HttpMethod.Post, path, body, key ?? Guid.NewGuid().ToString());

    public async Task<Guid> CreateAsync(long amount = 10_000, string? scenario = null) =>
        (await Post("/v1/payment-intents", new { reference = "order", amount_minor = amount, currency = "THB", sandbox_scenario = scenario })).Expect(201).Id;
    public async Task<Guid> AuthorizedAsync(long amount = 10_000, string? scenario = null)
    {
        var id = await CreateAsync(amount, scenario);
        await FinishAsync(id, "authorize", "AUTHORIZED");
        return id;
    }
    public async Task<Guid> CapturedAsync(long amount = 10_000, string? scenario = null)
    {
        var id = await AuthorizedAsync(amount, scenario);
        await FinishAsync(id, "capture", "CAPTURED");
        return id;
    }

    /// <summary>Set-up step. On a busy machine the provider can be slower than the timeout; 202 is then the right answer and the result follows.</summary>
    private async Task FinishAsync(Guid id, string action, string status)
    {
        var r = await Post($"/v1/payment-intents/{id}/{action}");
        if (r.Status != HttpStatusCode.Accepted) r.Expect(200);
        else await PseSystem.WaitAsync($"set-up {action}", async () => await StatusAsync(id) == status);
    }
    public Task<ApiResult> Refund(Guid id, long? amount = null, string? key = null) => Post($"/v1/payment-intents/{id}/refunds", new { amount_minor = amount }, key);
    public async Task<JsonElement> PaymentAsync(Guid id) => (await Get($"/v1/payment-intents/{id}")).Expect(200).Json;
    public async Task<string> StatusAsync(Guid id) => (await PaymentAsync(id)).GetProperty("payment").GetProperty("status").GetString()!;
}

public sealed record SimStatement(string BatchRef, DateTime CoverageThrough, int Lines, string Csv, List<SeededTruth> Truth);
public sealed record SeededTruth(string ProviderRef, string CaseKind);

/// <summary>
/// The whole system over real HTTP and real PostgreSQL: API, worker and provider simulator, each on its own port,
/// the simulator with its own database.
/// </summary>
public class PseSystem : IAsyncLifetime
{
    public const string ProviderKey = "test-provider-key-000001";
    public const string WebhookSecret = "test-webhook-secret-00001";
    public const string MasterSecret = "test-master-secret-0000000000000001";

    public TestDatabase Db { get; private set; } = null!;
    public string ApiUrl { get; } = $"http://127.0.0.1:{FreePort()}";
    public string ProviderUrl { get; } = $"http://127.0.0.1:{FreePort()}";
    public ApiUser Merchant { get; private set; } = null!;
    public ApiUser OtherMerchant { get; private set; } = null!;
    public ApiUser Operator { get; private set; } = null!;
    public ApiUser Approver { get; private set; } = null!;
    public ApiUser Auditor { get; private set; } = null!;
    public Guid MerchantId { get; private set; }
    public Guid OtherMerchantId { get; private set; }
    public WebApplication Api { get; private set; } = null!;
    public WebApplication Worker { get; private set; } = null!;
    private string simConnection = "";
    private WebApplication? provider;
    private readonly HttpClient http = new(new SocketsHttpHandler { MaxConnectionsPerServer = 200 }) { Timeout = TimeSpan.FromSeconds(30) };

    protected virtual bool RunWorker => true;
    protected virtual bool SeedsPeople => true;
    protected virtual Dictionary<string, string?> Extra => [];

    public Dictionary<string, string?> Settings(string url) => new(new Dictionary<string, string?>
    {
        ["urls"] = url,
        ["Database:ConnectionString"] = Db.AppConnection,
        ["Provider:BaseUrl"] = ProviderUrl, ["Provider:ApiKey"] = ProviderKey, ["Provider:TimeoutMs"] = "1500", ["Provider:WebhookSecrets:0"] = WebhookSecret,
        ["Notifications:MasterSecret"] = MasterSecret, ["Notifications:AllowedHosts:0"] = new Uri(ProviderUrl).Authority, ["Notifications:MaxTries"] = "3", ["Notifications:BaseDelayMs"] = "50",
        ["Recovery:GraceMs"] = "2500", ["Recovery:BaseDelayMs"] = "150", ["Recovery:MaxDelayMs"] = "1000",
        ["RateLimit:PerSecond"] = "100000", ["RateLimit:PerAddress"] = "100000", ["RateLimit:SignInsPerMinute"] = "10000", ["Worker:PollMs"] = "50", ["Worker:VerifySeconds"] = "0",
    }.Concat(Extra).GroupBy(p => p.Key).ToDictionary(g => g.Key, g => g.Last().Value));

    public virtual async Task InitializeAsync()
    {
        Db = await TestDatabase.CreateAsync();
        simConnection = await TestDatabase.CreateEmptyAsync();
        await StartHostsAsync(new()
        {
            ["urls"] = ProviderUrl, ["Sim:ConnectionString"] = simConnection, ["Sim:ApiKey"] = ProviderKey, ["Sim:WebhookSecret"] = WebhookSecret,
            ["Sim:WebhookUrl"] = ApiUrl + "/v1/webhooks/mock", ["Sim:HoldReplyMs"] = "2500", ["Sim:PendingMs"] = "600",
        });

        if (!SeedsPeople) return;
        (MerchantId, Merchant) = await NewMerchantAsync("Mango Stall", 300);
        (OtherMerchantId, OtherMerchant) = await NewMerchantAsync("Noodle Bar", 250);
        Operator = await StaffAsync("operator", "olivia");
        Approver = await StaffAsync("approver", "anan");
        Auditor = await StaffAsync("auditor", "aim");
    }

    protected virtual async Task StartHostsAsync(Dictionary<string, string?> simulatorSettings)
    {
        provider = ProviderSimulator.SimulatorApp.Build([], b => Configure(b, simulatorSettings));
        Api = NewApi(ApiUrl);
        Worker = Pse.Worker.WorkerApp.Build([], b => Configure(b, Settings("http://127.0.0.1:0")));
        await provider.StartAsync();
        await Api.StartAsync();
        if (RunWorker) await Worker.StartAsync();
    }

    public WebApplication NewApi(string url) => Pse.Api.ApiApp.Build([], b => Configure(b, Settings(url)));

    protected virtual async Task StopHostsAsync()
    {
        if (RunWorker) await Worker.StopAsync();
        await Api.StopAsync();
        await provider!.StopAsync();
        await Task.WhenAll(Api.DisposeAsync().AsTask(), Worker.DisposeAsync().AsTask(), provider.DisposeAsync().AsTask());
    }

    public async Task<(Guid Id, ApiUser User)> NewMerchantAsync(string name, int feeBps, string? webhookPath = null, string category = "other")
    {
        var access = new AccessService(Db.App, new NotificationOptions { AllowedHosts = [new Uri(ProviderUrl).Authority] }, new AccessOptions());
        var id = await access.CreateMerchantAsync(Actor.System, name, feeBps, webhookPath is null ? null : ProviderUrl + webhookPath, category: category);
        var key = await Db.App.InTransactionAsync(c => AccessService.IssueAsync(c, Roles.Merchant, id, name));
        return (id, User(key.Token));
    }

    public async Task<ApiUser> StaffAsync(string role, string name) => User((await Db.App.InTransactionAsync(c => AccessService.IssueAsync(c, role, null, name))).Token);
    public ApiUser User(string token) => new(http, ApiUrl, token);
    public ApiUser Anonymous => User("");
    private ApiUser Sim => new(http, ProviderUrl, ProviderKey);

    /// <summary>What the provider itself says it did for one payment or batch. Independent of our own records.</summary>
    public async Task<JsonElement[]> ProviderOperationsAsync(Guid group, string kind) =>
        [.. (await Sim.Get($"/sim/operations?group={group}")).Expect(200).Json.EnumerateArray().Where(o => o.GetProperty("kind").GetString() == kind)];
    public async Task<JsonElement[]> SinkAsync(string merchant) => [.. (await Sim.Get($"/sink/{merchant}")).Expect(200).Json.EnumerateArray()];

    public async Task<SimStatement> CutStatementAsync(int errors = 0, int seed = 1) => Shared.Json.Read<SimStatement>((await Sim.Post("/sim/statements", new { errors, seed })).Expect(200).Raw);
    public Task<ApiResult> ImportAsync(SimStatement s, string source = "mock") => Operator.Post("/v1/admin/reconciliation/import", new { source, csv = s.Csv, coverage_through = s.CoverageThrough });
    public async Task ReconcileAsync() => Assert.Equal(0, (await ImportAsync(await CutStatementAsync())).Expect(201).Long("cases_opened"));

    public async Task<ApiResult> SendWebhookAsync(object body, string? secret = null, DateTimeOffset? at = null, string? signature = null)
    {
        var bytes = Encoding.UTF8.GetBytes(Shared.Json.Write(body));
        using var request = new HttpRequestMessage(HttpMethod.Post, ApiUrl + "/v1/webhooks/mock") { Content = new ByteArrayContent(bytes) };
        request.Headers.TryAddWithoutValidation(Signatures.Header, signature ?? Signatures.Sign(bytes, secret ?? WebhookSecret, at ?? DateTimeOffset.UtcNow));
        using var response = await http.SendAsync(request);
        return new ApiResult(response.StatusCode, await response.Content.ReadAsStringAsync(), response.Headers);
    }

    public Task<long> ScalarAsync(string sql, object? args = null) => Db.App.SingleOrDefaultAsync<long>(sql, args);
    public Task<long> BalanceAsync(string code) => ScalarAsync("select b.balance_minor from ledger.account a join ledger.account_balance b on b.account_id = a.id where a.code = @code", new { code });
    public Task<long> PayableAsync(Guid merchant) => BalanceAsync($"merchant_payable:{merchant}:THB");

    public static async Task WaitAsync(string what, Func<Task<bool>> condition, int seconds = 15)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < until)
        {
            if (await condition()) return;
            await Task.Delay(50);
        }
        Assert.Fail($"Timed out after {seconds}s waiting for: {what}");
    }

    public Task WaitForStatusAsync(ApiUser user, Guid id, string status) => WaitAsync($"payment to become {status}", async () => await user.StatusAsync(id) == status);

    public async Task<Batch> SettleAsync(Guid merchant, string? scenario = null, bool approve = true)
    {
        var batch = Shared.Json.Read<Batch>((await Operator.Post("/v1/admin/settlements", new { merchant_id = merchant, sandbox_scenario = scenario })).Expect(201).Raw);
        if (approve) (await Approver.Post($"/v1/admin/settlements/{batch.Id}/approve", new { expected_amount_minor = batch.AmountMinor })).Expect(200);
        return batch;
    }
    public async Task<string> BatchStatusAsync(Guid id, Browser? reader = null) =>
        (reader is null ? await Auditor.Get($"/v1/admin/settlements/{id}") : await reader.Api(HttpMethod.Get, $"/v1/admin/settlements/{id}")).Expect(200).Json.GetProperty("batch").GetProperty("status").GetString()!;
    public Task WaitForBatchAsync(Guid id, string status, Browser? reader = null) => WaitAsync($"batch to become {status}", async () => await BatchStatusAsync(id, reader) == status);

    public static void Configure(WebApplicationBuilder b, Dictionary<string, string?> settings)
    {
        b.Environment.EnvironmentName = "Testing";
        b.Configuration.AddInMemoryCollection(settings);
        b.WebHost.UseSetting("urls", settings["urls"]);
        b.Logging.ClearProviders();
    }

    private static int nextPort = Random.Shared.Next(15_000, 30_000);

    /// <summary>
    /// Counts up below the range Linux uses for outgoing connections. Asking the system for "any free port" is a race:
    /// another test's outgoing connection can take the port before the server binds it.
    /// </summary>
    public static int FreePort()
    {
        while (true)
        {
            var port = Interlocked.Increment(ref nextPort);
            try { using var probe = new TcpListener(IPAddress.Loopback, port); probe.Start(); return port; }
            catch (SocketException) { }
        }
    }

    /// <summary>Every suite ends by re-checking every financial invariant on whatever state its tests left behind.</summary>
    public virtual async Task DisposeAsync()
    {
        await StopHostsAsync();
        try { await Db.AssertInvariantsAsync(); }
        finally
        {
            await Db.DisposeAsync();
            await TestDatabase.DropAsync(simConnection);
        }
    }
}
