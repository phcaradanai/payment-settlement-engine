using System.Net;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Pse.Shared;

namespace Pse.Composition;

public sealed class HttpOptions
{
    /// <summary>Networks of the reverse proxy that ends TLS, such as 10.0.4.0/24. Only from there are X-Forwarded-For and X-Forwarded-Proto believed.</summary>
    public string[] TrustedProxies { get; set; } = [];
    /// <summary>Refuse requests that did not arrive over TLS. Always on in Production.</summary>
    public bool RequireHttps { get; set; }
}

/// <summary>
/// What an installation has to have before it may call itself Production. Checked when it starts, all at once, so that a missing setting is
/// found by whoever deploys and not by whoever attacks. Every environment counts as Production unless it is known to handle made-up money.
/// </summary>
public static class ProductionRules
{
    public enum Part { Api, Worker, Tools }

    public static void Require(IConfiguration config, string environment, Part part)
    {
        if (!Installation.IsProduction(environment)) return;
        var isShop = Installation.IsShop(environment);
        var problems = (isShop ? ShopProblems(config, part) : Problems(config, part)).ToArray();
        if (problems.Length > 0 && isShop) throw new InvalidOperationException($"These settings are not fit for a shop:{string.Concat(problems.Select(p => $"\n  - {p}"))}");
        if (problems.Length > 0) throw new InvalidOperationException($"These settings are not fit for Production (set ASPNETCORE_ENVIRONMENT=Sandbox for a demo):{string.Concat(problems.Select(p => $"\n  - {p}"))}");
    }

    /// <summary>Names settings and never their values: this ends up in logs.</summary>
    public static IEnumerable<string> Problems(IConfiguration config, Part part)
    {
        foreach (var name in part == Part.Tools ? ["Database:ConnectionString", "Tools:OwnerConnection"] : new[] { "Database:ConnectionString" })
            if (config[name] is { Length: > 0 } connection && Unprotected(connection)) yield return $"{name}: needs SSL Mode=VerifyFull, so that the ledger is only ever sent to our own database.";
        if (config.GetValue<bool>("Sandbox:Enabled") || config.GetSection("Sandbox:Personas").GetChildren().Any()) yield return "Sandbox: hands out demo sign-ins and must be off.";
        if (part == Part.Tools) yield break;

        if (!IsHttps(config["Provider:BaseUrl"])) yield return "Provider:BaseUrl: needs an https address.";
        if (config.GetValue("Provider:Sandbox", true)) yield return "Provider:Sandbox: has to be set to false, so that merchants cannot ask for simulated failures.";
        List<(string Path, string? Value)> secrets = [.. config.GetSection("Provider:WebhookSecrets").GetChildren().Select(s => (s.Path, s.Value)), .. new[] { "Provider:ApiKey", "Notifications:MasterSecret" }.Select(n => (n, config[n]))];
        if (part == Part.Api) secrets.Add(("Sso:ClientSecret", config["Sso:ClientSecret"]));
        foreach (var (name, value) in secrets.Where(s => IsWeak(s.Value)))
            yield return $"{name}: needs a random value of at least 24 characters.";
        foreach (var shared in secrets.Where(s => s.Value is { Length: > 0 }).GroupBy(s => s.Value).Where(g => g.Count() > 1)) yield return $"{string.Join(" and ", shared.Select(s => s.Path))}: must not be the same.";

        if (part == Part.Worker)
        {
            if (config["Worker:Brokers"] is { Length: > 0 })
            {
                if (config["Worker:Kafka:security.protocol"]?.Replace("_", "", StringComparison.Ordinal).ToLowerInvariant() is not ("ssl" or "saslssl")) yield return "Worker:Kafka:security.protocol: needs to be ssl or sasl_ssl.";
                if (config.GetValue("Worker:TopicReplicas", 1) < 3) yield return "Worker:TopicReplicas: needs at least 3, so that losing one broker loses no event.";
            }
            yield break;
        }
        var http = config.GetSection("Http").Get<HttpOptions>() ?? new HttpOptions();
        if (http.TrustedProxies.Length == 0 && !config.GetSection("Kestrel:Certificates").Exists()) yield return "Http:TrustedProxies: name the network of the proxy that ends TLS, or give the API a certificate of its own (Kestrel:Certificates).";
        if (http.TrustedProxies.Any(n => !IPNetwork.TryParse(n, out var network) || network.PrefixLength < 8)) yield return "Http:TrustedProxies: every entry has to be a network such as 10.0.4.0/24, and not half the internet.";
        if (config["AllowedHosts"] is not { Length: > 0 } hosts || hosts.Contains('*')) yield return "AllowedHosts: name the host names of the console and the API.";
        if (!IsHttps(config["Sso:Authority"])) yield return "Sso:Authority: staff have to sign in with a company account, over https.";
        if (config["Sso:ClientId"] is not { Length: > 0 }) yield return "Sso:ClientId: is missing.";
        if (!config.GetSection("Sso:RequiredAmr").GetChildren().Any() && !config.GetSection("Sso:RequiredAcr").GetChildren().Any()) yield return "Sso:RequiredAmr or Sso:RequiredAcr: say how the ID token shows that a second factor was used, for example amr mfa.";
        if (config.GetValue("Access:StaffKeys", true)) yield return "Access:StaffKeys: has to be set to false. Staff sign in as themselves.";
    }

    /// <summary>For the shop on its own computer. It may do without TLS as long as nobody else can reach it.</summary>
    public static IEnumerable<string> ShopProblems(IConfiguration config, Part part)
    {
        foreach (var name in part == Part.Tools ? ["Database:ConnectionString", "Tools:OwnerConnection"] : new[] { "Database:ConnectionString" })
            if (config[name] is { Length: > 0 } connection && Unprotected(connection) && !IsNextDoor(connection)) yield return $"{name}: a database on another computer needs SSL Mode=VerifyFull.";
        if (config.GetValue<bool>("Sandbox:Enabled") || config.GetSection("Sandbox:Personas").GetChildren().Any()) yield return "Sandbox: hands out demo sign-ins and must be off.";
        if (part == Part.Tools) yield break;
        if (config.GetValue("Provider:Enabled", true)) yield return "Provider:Enabled: has to be set to false. An installation that charges cards holds other people's money, and that needs everything Production asks for.";
        if (IsWeak(config["Notifications:MasterSecret"])) yield return "Notifications:MasterSecret: needs a random value of at least 24 characters.";
        if (part == Part.Worker) yield break;
        if (config.GetValue("Access:StaffKeys", true)) yield return "Access:StaffKeys: has to be set to false. There are no platform staff here.";
        if (config["AllowedHosts"] is not { Length: > 0 } hosts || hosts.Contains('*')) { yield return "AllowedHosts: name the addresses of the shop, for example localhost;127.0.0.1."; yield break; }
        if (Installation.IsOnlyThisComputer(hosts)) yield break;
        var http = config.GetSection("Http").Get<HttpOptions>() ?? new HttpOptions();
        if (http.TrustedProxies.Length == 0 && !config.GetSection("Kestrel:Certificates").Exists()) yield return "Http:TrustedProxies: other computers can reach this shop, so name the network of the proxy that ends TLS.";
        if (config.GetValue<bool>("Shop:Setup") && !config.GetValue<bool>("Shop:SignUp") && IsWeak(config["Shop:SetupCode"])) yield return "Shop:SetupCode: others can reach this address, so the first one to open a shop has to know a random value of at least 24 characters. Otherwise a stranger who comes by owns it.";
    }

    private static bool IsWeak(string? secret) => secret is not { Length: >= 24 } v || v.Distinct().Count() < 10 || v.Contains("generate", StringComparison.OrdinalIgnoreCase) || v.Contains("change", StringComparison.OrdinalIgnoreCase);
    private static bool IsHttps(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;
    /// <summary>Containers of one compose file reach each other by a name without a dot, over a network inside the computer.</summary>
    private static bool IsNextDoor(string connection)
    {
        try { return new NpgsqlConnectionStringBuilder(connection).Host is { Length: > 0 } host && (host == "127.0.0.1" || !host.Contains('.')); }
        catch (ArgumentException) { return false; }
    }
    private static bool Unprotected(string connection)
    {
        try { return new NpgsqlConnectionStringBuilder(connection).SslMode != SslMode.VerifyFull; }
        catch (ArgumentException) { return true; }
    }
}
