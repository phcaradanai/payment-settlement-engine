using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Pse.Shared;

namespace Pse.Payments;

public sealed record ProviderOutcome(string ExternalId, string Kind, string Status, string ProviderRef, long AmountMinor, string Currency, string? Reason, DateTime? ProcessedAt)
{
    public bool IsFinal => Status is "SUCCEEDED" or "DECLINED";
}

/// <summary>
/// What we know after talking to the provider. <c>Unknown</c> covers timeouts, broken connections, 5xx and unreadable
/// replies: the operation may or may not have happened, and nobody may treat it as a failure.
/// </summary>
public abstract record ProviderReply
{
    public sealed record Known(ProviderOutcome Outcome) : ProviderReply;
    public sealed record NotFound : ProviderReply;
    public sealed record Unknown(string Error) : ProviderReply;
}

public interface IProviderClient
{
    Task<ProviderReply> SubmitAsync(Attempt attempt);
    Task<ProviderReply> LookupAsync(string externalId);
}

public sealed class ProviderOptions
{
    public string BaseUrl { get; set; } = "http://localhost:18082";
    public string ApiKey { get; set; } = "";
    public int TimeoutMs { get; set; } = 2000;
    /// <summary>Current secret first; add the previous one while rotating.</summary>
    public string[] WebhookSecrets { get; set; } = [];
    /// <summary>The provider is the simulator, which can be told to fail. A real one cannot, so there nobody may ask for it.</summary>
    public bool Sandbox { get; set; } = true;

    /// <summary>Off where no provider is connected. Such an installation takes cash and transfers, and refuses to charge a card.</summary>
    public bool Enabled { get; set; } = true;

    public void RequireEnabled()
    {
        if (!Enabled) throw DomainException.Conflict("cards_off", "No payment provider is connected, so cards cannot be charged. Take cash or a transfer.");
    }

    public void RequireSandboxFor(string? scenario)
    {
        if (scenario is not null && !Sandbox) throw DomainException.Invalid("sandbox_only", "sandbox_scenario only exists where payments are simulated.");
    }
}

public sealed class HttpProviderClient : IProviderClient
{
    private readonly HttpClient http;
    private readonly TimeSpan timeout;

    public HttpProviderClient(HttpClient http, ProviderOptions options)
    {
        this.http = http;
        timeout = TimeSpan.FromMilliseconds(options.TimeoutMs);
        http.BaseAddress = new Uri(options.BaseUrl);
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", options.ApiKey);
        http.Timeout = Timeout.InfiniteTimeSpan; // Bounded per call below.
    }

    public Task<ProviderReply> SubmitAsync(Attempt a) => SendAsync(a.Operation, () => new HttpRequestMessage(HttpMethod.Post, "/v1/operations")
    {
        Content = new StringContent(Json.Write(new
        {
            a.ExternalId, Kind = a.Operation, a.AmountMinor, a.Currency, a.ParentRef, a.Scenario,
            // Lets the simulator's operation log be grouped by payment or batch in tests and demos.
            GroupRef = (a.IntentId ?? a.BatchId).ToString(),
        }), Encoding.UTF8, "application/json"),
    });

    public Task<ProviderReply> LookupAsync(string externalId) =>
        SendAsync("LOOKUP", () => new HttpRequestMessage(HttpMethod.Get, $"/v1/operations/{Uri.EscapeDataString(externalId)}"));

    private async Task<ProviderReply> SendAsync(string operation, Func<HttpRequestMessage> build)
    {
        // Deliberately not linked to the caller's token: a merchant hanging up must not abandon a provider call half way.
        using var cts = new CancellationTokenSource(timeout);
        var watch = Stopwatch.StartNew();
        try
        {
            using var request = build();
            using var response = await http.SendAsync(request, cts.Token);
            if (response.StatusCode == HttpStatusCode.NotFound && request.Method == HttpMethod.Get) return new ProviderReply.NotFound();
            if (!response.IsSuccessStatusCode) return new ProviderReply.Unknown($"http_{(int)response.StatusCode}");
            return new ProviderReply.Known(Json.Read<ProviderOutcome>(await response.Content.ReadAsStringAsync(cts.Token)));
        }
        catch (OperationCanceledException) { return new ProviderReply.Unknown("timeout"); }
        catch (HttpRequestException e) { return new ProviderReply.Unknown($"connection: {e.HttpRequestError}"); }
        catch (IOException) { return new ProviderReply.Unknown("connection: reset"); }
        catch (JsonException) { return new ProviderReply.Unknown("unreadable reply"); }
        finally { Telemetry.ProviderCalled(operation, watch.Elapsed.TotalMilliseconds); }
    }
}
