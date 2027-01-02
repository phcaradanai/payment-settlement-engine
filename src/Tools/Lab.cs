using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Pse.Shared;

namespace Pse.Tools;

/// <summary>A check in a demo or drill did not hold. Printed without a stack trace, exit code 1.</summary>
public sealed class LabException(string message) : Exception(message);

public sealed record Reply(int Status, string Raw)
{
    public JsonElement Json => JsonDocument.Parse(Raw).RootElement;
    public string Text(string property) => Json.GetProperty(property).ToString();
    public long Long(string property) => Json.GetProperty(property).GetInt64();
    public Guid Id => Json.GetProperty("id").GetGuid();
    public Reply Expect(params int[] statuses) => statuses.Contains(Status) ? this : throw new LabException($"expected HTTP {string.Join(" or ", statuses)}, got {Status}: {Raw}");
}

/// <summary>One signed-in user of the public API. Everything a demo does goes through here, never through the database.</summary>
public sealed class User(HttpClient http, string baseUrl, string token)
{
    public async Task<Reply> SendAsync(HttpMethod method, string path, object? body = null, string? key = null)
    {
        using var request = new HttpRequestMessage(method, baseUrl + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
        if (body is not null) request.Content = new StringContent(Json.Write(body), Encoding.UTF8, "application/json");
        try
        {
            using var response = await http.SendAsync(request);
            return new Reply((int)response.StatusCode, await response.Content.ReadAsStringAsync());
        }
        catch (HttpRequestException e) { throw new LabException($"{baseUrl} cannot be reached: {e.Message}"); }
    }

    public Task<Reply> Get(string path) => SendAsync(HttpMethod.Get, path);
    public Task<Reply> Post(string path, object? body = null, string? key = null) => SendAsync(HttpMethod.Post, path, body, key ?? Guid.NewGuid().ToString());

    public async Task<Guid> CreateAsync(string reference, long amount, string? scenario = null) =>
        (await Post("/v1/payment-intents", new { reference, amount_minor = amount, currency = "THB", sandbox_scenario = scenario })).Expect(201).Id;
    public Task<Reply> Do(Guid id, string action, object? body = null, string? key = null) => Post($"/v1/payment-intents/{id}/{action}", body, key);
    public async Task<JsonElement> Payment(Guid id) => (await Get($"/v1/payment-intents/{id}")).Expect(200).Json;
    public async Task<string> Status(Guid id) => (await Payment(id)).GetProperty("payment").GetProperty("status").GetString()!;

    /// <summary>202 means the provider has not confirmed yet, so the caller waits for the final state like a real merchant would.</summary>
    public async Task<string> DoAndWait(Guid id, string action)
    {
        var r = await Do(id, action);
        r.Expect(200, 202);
        return r.Status == 200 ? r.Text("status") : await Lab.Until($"{action} of {id}", async () => await Status(id) is var s && !s.EndsWith("PENDING", StringComparison.Ordinal) ? s : null);
    }

    public async Task<Guid> Captured(string reference, long amount, string? scenario = null)
    {
        var id = await CreateAsync(reference, amount, scenario);
        foreach (var (action, expected) in new[] { ("authorize", "AUTHORIZED"), ("capture", "CAPTURED") })
            if (await DoAndWait(id, action) is var got && got != expected) throw new LabException($"{action} of {id} ended as {got}");
        return id;
    }
}

public sealed record Statement(string BatchRef, DateTime CoverageThrough, int Lines, string Csv, List<Planted> Truth);
public sealed record Planted(string ProviderRef, string CaseKind);
public sealed record Persona(string Name, string Role, string Token);

public sealed class Lab
{
    private readonly HttpClient http = new(new SocketsHttpHandler { MaxConnectionsPerServer = 128 }) { Timeout = TimeSpan.FromSeconds(60) };
    public IConfiguration Config { get; }
    public string ApiUrl { get; }
    private readonly string providerUrl;
    private readonly string providerKey;

    public Lab(IConfiguration config)
    {
        Config = config;
        ApiUrl = config["Tools:ApiUrl"] ?? "http://api:8080";
        providerUrl = config["Provider:BaseUrl"] ?? "http://provider:8080";
        providerKey = config["Provider:ApiKey"] ?? "";
    }

    public string Need(string key) => Config[key] is { Length: > 0 } v ? v : throw new LabException($"{key} is not set");
    public int Number(string key, int fallback) => int.TryParse(Config[key], out var v) ? v : fallback;
    public string OutDirectory(string name) => Directory.CreateDirectory(Path.Combine(Config["Tools:Out"] ?? "out", name)).FullName;

    public Persona[] Personas => Config.GetSection("Sandbox:Personas").GetChildren().Select(p => new Persona(p["Name"]!, p["Role"]!, p["Token"]!)).ToArray();
    public User As(string roleOrName) => new(http, ApiUrl, Personas.First(p => p.Role == roleOrName || p.Name == roleOrName).Token);
    public User WithToken(string token) => new(http, ApiUrl, token);
    private User Provider => new(http, providerUrl, providerKey);

    /// <summary>What the provider says it did. Independent of our own records, so it can contradict them.</summary>
    public async Task<JsonElement[]> ProviderDid(Guid group, string kind) =>
        [.. (await Provider.Get($"/sim/operations?group={group}")).Expect(200).Json.EnumerateArray().Where(o => o.GetProperty("kind").GetString() == kind)];
    /// <summary>Notifications that reached a demo merchant's receiver. One that somebody sent as a test is about no payment.</summary>
    public async Task<(string Type, string PaymentId)[]> SinkEvents(string merchant) =>
        [.. (await Provider.Get($"/sink/{merchant}")).Expect(200).Json.EnumerateArray().Select(e => (e.GetProperty("event_type").GetString()!, JsonDocument.Parse(e.GetProperty("body").GetString()!).RootElement.GetProperty("data").TryGetProperty("id", out var id) ? id.ToString() : ""))];
    public async Task<Statement> CutStatement(int errors, int seed) => Json.Read<Statement>((await Provider.Post("/sim/statements", new { errors, seed })).Expect(200).Raw);
    public Task<Reply> Import(Statement s) => As("operator").Post("/v1/admin/reconciliation/import", new { source = "mock", csv = s.Csv, coverage_through = s.CoverageThrough });

    public static async Task<T> Until<T>(string what, Func<Task<T?>> read, int seconds = 60) where T : class
    {
        for (var until = DateTime.UtcNow.AddSeconds(seconds); DateTime.UtcNow < until; await Task.Delay(200))
            if (await read() is { } value) return value;
        throw new LabException($"waited {seconds} s for {what}");
    }

    /// <summary>Waits until no provider call, event or notification is still in flight.</summary>
    public async Task Quiet(int seconds = 90) => await Until("the system to settle", async () =>
    {
        var s = (await As("auditor").Get("/v1/admin/ops/summary")).Expect(200);
        return s.Long("unresolved_attempts") + s.Long("outbox_backlog") + s.Long("webhooks_waiting") == 0 ? "quiet" : null;
    }, seconds);

    public async Task RequireSoundBooks()
    {
        var broken = (await As("auditor").Get("/v1/admin/ledger/verify")).Expect(200).Json.EnumerateArray().Where(c => c.GetProperty("violations").GetInt64() > 0).Select(c => c.ToString()).ToArray();
        if (broken.Length > 0) throw new LabException($"ledger invariants broken: {string.Join("; ", broken)}");
    }
}
