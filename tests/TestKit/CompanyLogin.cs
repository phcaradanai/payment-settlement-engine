using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Pse.Tests.TestKit;

public sealed record Employee(string Subject, string UserName, string[] Roles, string[] Methods);

/// <summary>
/// The sign-in service of a company, reduced to what OpenID Connect prescribes for the code flow with PKCE. It is as strict as a real one:
/// a code works once, only for the client that asked, and only with the verifier that fits. <see cref="Damage"/> makes it lie.
/// </summary>
public sealed class CompanyLogin : IAsyncDisposable
{
    public const string ClientId = "pse-console", ClientSecret = "test-client-secret-000001";
    private sealed record Grant(Employee Who, string RedirectUri, string Challenge, string? Nonce, DateTimeOffset AuthenticatedAt);

    private readonly RsaSecurityKey key = new(RSA.Create(2048)) { KeyId = "k1" }, stranger = new(RSA.Create(2048)) { KeyId = "k1" };
    private readonly ConcurrentDictionary<string, Grant> codes = new();
    private readonly WebApplication app;
    public string Url { get; } = $"http://127.0.0.1:{PseSystem.FreePort()}";
    public Employee SignedIn { get; set; } = new("1", "olivia", ["pse-operator"], ["pwd", "mfa"]);
    /// <summary>When the person last typed a password here. A session at the company lives on without asking, unless somebody insists.</summary>
    public DateTimeOffset AuthenticatedAt { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>How often somebody insisted.</summary>
    public int AskedAgain { get; private set; }
    /// <summary>"nonce", "audience", "issuer", "expired" or "signature": the ID token is wrong in this one way.</summary>
    public string? Damage { get; set; }

    public CompanyLogin()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseSetting("urls", Url);
        app = builder.Build();
        app.MapGet("/.well-known/openid-configuration", () => Results.Json(new
        {
            issuer = Url, authorization_endpoint = Url + "/authorize", token_endpoint = Url + "/token", jwks_uri = Url + "/keys", end_session_endpoint = Url + "/end",
            response_types_supported = new[] { "code" }, subject_types_supported = new[] { "public" }, id_token_signing_alg_values_supported = new[] { "RS256" },
        }));
        app.MapGet("/keys", () =>
        {
            var p = key.Rsa.ExportParameters(false);
            return Results.Json(new { keys = new[] { new { kty = "RSA", use = "sig", alg = "RS256", kid = "k1", n = Base64UrlEncoder.Encode(p.Modulus), e = Base64UrlEncoder.Encode(p.Exponent) } } });
        });
        app.MapGet("/authorize", (HttpRequest r) =>
        {
            string q(string name) => r.Query[name].ToString();
            if (q("client_id") != ClientId || q("response_type") != "code" || q("code_challenge_method") != "S256" || q("state").Length == 0 || !q("scope").Split(' ').Contains("openid")) return Results.BadRequest();
            var code = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            if (q("prompt") == "login" && q("max_age") == "0") (AuthenticatedAt, AskedAgain) = (DateTimeOffset.UtcNow, AskedAgain + 1);
            codes[code] = new Grant(SignedIn, q("redirect_uri"), q("code_challenge"), q("nonce"), AuthenticatedAt);
            return Results.Redirect($"{q("redirect_uri")}?code={code}&state={Uri.EscapeDataString(q("state"))}");
        });
        app.MapPost("/token", async (HttpRequest r) =>
        {
            var f = await r.ReadFormAsync();
            if (f["client_id"] != ClientId || f["client_secret"] != ClientSecret || !codes.TryRemove(f["code"].ToString(), out var g) || f["redirect_uri"] != g.RedirectUri
                || Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(f["code_verifier"].ToString()))) != g.Challenge) return Results.Json(new { error = "invalid_grant" }, statusCode: 400);
            var now = DateTime.UtcNow.AddHours(Damage == "expired" ? -2 : 0);
            var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = Damage == "issuer" ? "https://elsewhere.test" : Url, Audience = Damage == "audience" ? "another-app" : ClientId, IssuedAt = now, NotBefore = now, Expires = now.AddMinutes(5),
                SigningCredentials = new SigningCredentials(Damage == "signature" ? stranger : key, SecurityAlgorithms.RsaSha256),
                Claims = new Dictionary<string, object> { ["sub"] = g.Who.Subject, ["preferred_username"] = g.Who.UserName, ["roles"] = g.Who.Roles, ["amr"] = g.Who.Methods, ["nonce"] = Damage == "nonce" ? "another" : g.Nonce!, ["auth_time"] = g.AuthenticatedAt.ToUnixTimeSeconds() },
            });
            return Results.Json(new { access_token = "unused", token_type = "Bearer", expires_in = 300, id_token = token });
        });
    }

    public Task StartAsync() => app.StartAsync();
    public ValueTask DisposeAsync() => app.DisposeAsync();
}

/// <summary>A browser as far as signing in needs one: it follows redirects one at a time and keeps cookies, also "secure" ones, as browsers do on localhost.</summary>
public sealed class Browser(string home) : IDisposable
{
    private readonly HttpClient http = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
    public Dictionary<string, string> Cookies { get; } = [];
    public List<string> SetCookies { get; } = [];
    /// <summary>Where this browser seems to be. Only for a system that trusts a proxy on this computer.</summary>
    public string? Address { get; init; }

    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, object? body = null, string? site = "same-origin", string? origin = null, bool byPerson = false, string? key = null)
    {
        var uri = new Uri(new Uri(home), url);
        using var request = new HttpRequestMessage(method, uri);
        if (body is not null) request.Content = new StringContent(Shared.Json.Write(body), Encoding.UTF8, "application/json");
        if (site is not null) request.Headers.Add("Sec-Fetch-Site", site);
        if (origin is not null) request.Headers.Add("Origin", origin);
        if (byPerson) request.Headers.Add("Pse-Person", "1");
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
        if (Address is not null) request.Headers.Add("X-Forwarded-For", Address);
        var isHome = uri.Authority == new Uri(home).Authority;
        if (isHome && Cookies.Count > 0) request.Headers.Add("Cookie", string.Join("; ", Cookies.Select(c => $"{c.Key}={c.Value}")));
        var response = await http.SendAsync(request);
        if (isHome && response.Headers.TryGetValues("Set-Cookie", out var set))
            foreach (var line in set)
            {
                SetCookies.Add(line);
                var (name, value) = (line[..line.IndexOf('=')], line[(line.IndexOf('=') + 1)..].Split(';')[0]);
                if (value.Length == 0) Cookies.Remove(name); else Cookies[name] = value;
            }
        return response;
    }

    /// <returns>Where the console opens again.</returns>
    public async Task<string> SignInAsync(string start = "/v1/session/start")
    {
        for (var url = start; ;)
        {
            using var response = await SendAsync(HttpMethod.Get, url, site: null);
            Assert.True((int)response.StatusCode == 302, $"{url}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
            url = response.Headers.Location!.ToString();
            if (url.StartsWith('/')) return url;
        }
    }
    public async Task<ApiResult> Api(HttpMethod method, string path, object? body = null, string? site = "same-origin", string? origin = null, bool byPerson = false, string? key = null)
    {
        using var r = await SendAsync(method, path, body, site, origin, byPerson, key);
        return new ApiResult(r.StatusCode, await r.Content.ReadAsStringAsync(), r.Headers);
    }
    public void Dispose() => http.Dispose();
}
