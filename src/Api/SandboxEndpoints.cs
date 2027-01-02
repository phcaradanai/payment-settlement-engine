using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Pse.Payments;
using Pse.Shared;

namespace Pse.Api;

public sealed record SandboxStatementRequest(int Errors = 0, int Seed = 1);
public sealed record SandboxStatement(string BatchRef, DateTime CoverageThrough, int Lines, string Csv, string Sha256);

/// <summary>Helpers for the local demo. Not mapped at all unless Sandbox:Enabled is set.</summary>
public static class SandboxEndpoints
{
    private sealed record SimulatorStatement(string BatchRef, DateTime CoverageThrough, int Lines, string Csv);

    public static void Map(WebApplication app, SandboxOptions options)
    {
        if (!options.Enabled) return;
        var group = app.MapGroup("/v1/sandbox").WithTags("Sandbox");
        group.MapGet("/personas", () => options.Personas.Select(p => new { p.Name, p.Role, p.Token, p.Category })).Open().WithSummary("Demo credentials (synthetic, local only)");
        group.MapPost("/provider-statement", async (SandboxStatementRequest? body, IHttpClientFactory http, ProviderOptions provider, CancellationToken ct) =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(provider.BaseUrl), "/sim/statements"))
            {
                Content = new StringContent(Json.Write(body ?? new()), Encoding.UTF8, "application/json"),
                Headers = { Authorization = new AuthenticationHeaderValue("Bearer", provider.ApiKey) },
            };
            using var response = await http.CreateClient("simulator").SendAsync(request, ct);
            response.EnsureSuccessStatusCode();
            // The simulator also returns the list of errors it planted. It stops here: the console and the reconciler must find them.
            var s = Json.Read<SimulatorStatement>(await response.Content.ReadAsStringAsync(ct));
            return new SandboxStatement(s.BatchRef, s.CoverageThrough, s.Lines, s.Csv, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s.Csv))));
        }).Roles(Roles.Operator).WithSummary("Ask the simulated provider for its next statement");
    }
}
