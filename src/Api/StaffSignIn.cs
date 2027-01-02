using System.Globalization;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Xml.Linq;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Pse.Payments;
using Pse.Shared;

namespace Pse.Api;

public sealed class SsoOptions
{
    /// <summary>The company's OpenID Connect provider. Empty turns sign-in with a company account off.</summary>
    public string Authority { get; set; } = "";
    public string ClientId { get; set; } = "";
    public string ClientSecret { get; set; } = "";
    /// <summary>Shown on the sign-in button.</summary>
    public string Name { get; set; } = "your company account";
    public string[] Scopes { get; set; } = ["openid", "profile"];
    public string NameClaim { get; set; } = "preferred_username";
    /// <summary>The claim of the ID token that lists what a person may do, and the value that stands for each role here.</summary>
    public string RoleClaim { get; set; } = "roles";
    public string OperatorRole { get; set; } = "pse-operator";
    public string ApproverRole { get; set; } = "pse-approver";
    public string AuditorRole { get; set; } = "pse-auditor";
    /// <summary>If set, the ID token must name one of these methods ("amr") or levels ("acr"), for example mfa. This is how a second factor is enforced and not only hoped for.</summary>
    public string[] RequiredAmr { get; set; } = [];
    public string[] RequiredAcr { get; set; } = [];

    public bool Enabled => Authority.Length > 0;
    public bool IsLocal => Uri.TryCreate(Authority, UriKind.Absolute, out var u) && (u.IsLoopback || u.Host.EndsWith(".localhost", StringComparison.Ordinal));
}

/// <param name="Sandbox">No real money: the provider behind this installation is a simulator.</param>
/// <param name="ShopAccounts">People of a shop sign in with a name and a password.</param>
/// <param name="SignUp">Anybody may open a shop here.</param>
/// <param name="NeedsSetup">There is no shop yet, and whoever opens this page may open the first one.</param>
public sealed record SessionOptions(string? SingleSignOn, bool StaffKeys, bool Sandbox, bool ShopAccounts, bool NeedsSetup, bool SignUp);
public sealed record SignedOut(string? ProviderSignOutUrl);

/// <summary>
/// Staff sign in with OpenID Connect: authorization code flow with PKCE, done by the server. The browser gets a session of ours in a cookie that scripts
/// cannot read. It sees a token of the provider only when signing out: the ID token, on its way back to where it came from. See ADR 0009.
/// </summary>
public static class StaffSignIn
{
    public const string Cookie = "__Host-pse";
    /// <summary>Sent by the console with the first request after somebody touched the keyboard or the mouse.</summary>
    public const string PersonHeader = "Pse-Person";
    private const string Scheme = "company-account", IdToken = "id_token", AskedAgainAt = "asked_again_at";
    private static readonly CookieOptions CookieOptions = new() { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict, Path = "/", IsEssential = true };

    public static void Add(IServiceCollection services, SsoOptions sso)
    {
        services.AddSingleton(sso);
        if (!sso.Enabled) return;
        services.AddDataProtection().SetApplicationName("pse");
        services.AddSingleton<IConfigureOptions<KeyManagementOptions>>(s => new ConfigureOptions<KeyManagementOptions>(o => o.XmlRepository = new KeysInDatabase(s.GetRequiredService<Db>())));
        // A framework with one scheme would use it for every request. With this one beside it, there is no default, and AuthMiddleware decides alone.
        services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, OwnSession>(nameof(OwnSession), null).AddOpenIdConnect(Scheme, o =>
        {
            o.SignInScheme = nameof(OwnSession); // Never reached: OnTicketReceived opens the session and ends the request.
            (o.Authority, o.ClientId, o.ClientSecret) = (sso.Authority, sso.ClientId, sso.ClientSecret);
            o.RequireHttpsMetadata = !sso.IsLocal;
            (o.ResponseType, o.ResponseMode, o.UsePkce) = (OpenIdConnectResponseType.Code, OpenIdConnectResponseMode.Query, true);
            o.CallbackPath = "/v1/session/callback";
            (o.RemoteSignOutPath, o.SignedOutCallbackPath) = (default, default);
            o.Scope.Clear();
            foreach (var scope in sso.Scopes) o.Scope.Add(scope);
            (o.MapInboundClaims, o.SaveTokens, o.DisableTelemetry) = (false, false, true);
            o.ClaimActions.Clear(); // They would remove iss and acr before we can look at them.
            o.RemoteAuthenticationTimeout = TimeSpan.FromMinutes(10);
            foreach (var cookie in new[] { o.CorrelationCookie, o.NonceCookie }) (cookie.SameSite, cookie.SecurePolicy) = (SameSiteMode.Lax, CookieSecurePolicy.Always);
            o.Events.OnRedirectToIdentityProvider = context =>
            {
                if (sso.RequiredAcr.Length > 0) context.ProtocolMessage.AcrValues = string.Join(' ', sso.RequiredAcr);
                return Task.CompletedTask;
            };
            o.Events.OnTokenValidated = context => { context.Properties!.Items[IdToken] = context.TokenEndpointResponse?.IdToken; return Task.CompletedTask; };
            o.Events.OnTicketReceived = async context =>
            {
                context.HandleResponse();
                var http = context.HttpContext;
                try
                {
                    var who = await IdentifyAsync(http, sso, context.Principal!) with { IdToken = context.Properties?.Items[IdToken] };
                    // Whoever sits at the browser can take the question out of the address on the way. The provider signs when it last asked.
                    // One that leaves this out breaks OpenID Connect, and locking everybody out would not mend it.
                    if (context.Properties!.Items.TryGetValue(AskedAgainAt, out var asked) && long.TryParse(context.Principal!.FindFirst("auth_time")?.Value, out var answered) && answered < long.Parse(asked!, CultureInfo.InvariantCulture) - 60)
                        throw new DomainException(403, "sign_in_again", "The provider did not ask again who this is.");
                    http.Response.Cookies.Append(Cookie, await http.RequestServices.GetRequiredService<StaffSessions>().OpenAsync(who, http.TraceIdentifier), CookieOptions);
                    http.Response.Redirect(context.ReturnUri ?? "/");
                }
                catch (DomainException e) { http.Response.Redirect($"/?sign_in={e.Code}"); }
            };
            o.Events.OnRemoteFailure = context =>
            {
                context.HandleResponse();
                Telemetry.AuthFailures.Add(1, new KeyValuePair<string, object?>("reason", "sso"));
                // The message of the library can quote what the browser sent, so only its kind is logged.
                context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Pse.Api.SignIn").LogWarning("Sign-in with the company account failed: {Kind}", context.Failure?.GetType().Name);
                context.HttpContext.Response.Redirect("/?sign_in=failed");
                return Task.CompletedTask;
            };
        });
    }

    private static async Task<StaffIdentity> IdentifyAsync(HttpContext http, SsoOptions sso, ClaimsPrincipal token)
    {
        string? One(string type) => token.FindFirst(type)?.Value;
        var (issuer, subject) = (One("iss"), One("sub"));
        if (string.IsNullOrEmpty(issuer) || string.IsNullOrEmpty(subject)) throw new DomainException(403, "failed", "The ID token does not say who signed in.");
        var name = One(sso.NameClaim) ?? subject;
        async Task<DomainException> RefuseAsync(string code, string reason)
        {
            await http.RequestServices.GetRequiredService<AccessService>().DenyAsync(new Actor(name, "none", null, http.TraceIdentifier), "staff.sign_in", $"subject:{subject}", reason);
            return new DomainException(403, code, reason);
        }
        if (sso.RequiredAmr.Length + sso.RequiredAcr.Length > 0 && !token.FindAll("amr").Any(c => sso.RequiredAmr.Contains(c.Value)) && !token.FindAll("acr").Any(c => sso.RequiredAcr.Contains(c.Value)))
            throw await RefuseAsync("second_factor_required", "signed in without the required second factor");
        var held = token.FindAll(sso.RoleClaim).Select(c => c.Value).ToHashSet(StringComparer.Ordinal);
        var roles = new[] { (sso.OperatorRole, Roles.Operator), (sso.ApproverRole, Roles.Approver), (sso.AuditorRole, Roles.Auditor) }.Where(r => held.Contains(r.Item1)).Select(r => r.Item2).ToArray();
        return roles switch
        {
            [var role] => new StaffIdentity(issuer, subject, name, role),
            [] => throw await RefuseAsync("no_role", "has no role in this system"),
            // Preparing a payout and approving it are kept apart. Somebody who could do either has to be sorted out where roles are given.
            _ => throw await RefuseAsync("several_roles", $"has several roles: {string.Join(", ", roles)}"),
        };
    }

    public static void Map(WebApplication app, SsoOptions sso, AccessOptions access, ProviderOptions provider, ShopOptions shop)
    {
        var session = app.MapGroup("/v1/session").WithTags("Access");
        session.MapGet("/options", async (ShopAccounts accounts, CancellationToken ct) => new SessionOptions(sso.Enabled ? sso.Name : null, access.StaffKeys, provider is { Enabled: true, Sandbox: true }, shop.Accounts, await accounts.NeedsSetupAsync(ct), shop is { Accounts: true, SignUp: true })).Open().WithSummary("Read which ways to sign in there are");
        session.MapGet("/start", async (string? returnTo, HttpContext h, StaffSessions sessions, CancellationToken ct) =>
        {
            if (!sso.Enabled) throw DomainException.NotFound("Sign-in with a company account");
            // Only a path of this console. Anything else would let a link to us send people elsewhere after they signed in.
            var target = returnTo is ['/', not ('/' or '\\'), ..] && !returnTo.Any(char.IsControl) ? returnTo : "/";
            var properties = new OpenIdConnectChallengeProperties { RedirectUri = target };
            // The provider's own session usually lives longer than ours. Without this, an abandoned screen would be one click away from being signed in again.
            if (h.Request.Cookies[Cookie] is { } old && await sessions.RanOutAsync(old, ct))
            {
                (properties.Prompt, properties.MaxAge) = ("login", TimeSpan.Zero);
                properties.Items[AskedAgainAt] = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            }
            try { await h.ChallengeAsync(Scheme, properties); }
            catch (Exception e) when (e is InvalidOperationException or IOException or HttpRequestException)
            {
                h.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Pse.Api.SignIn").LogError(e, "The company's sign-in service cannot be reached");
                h.Response.Redirect("/?sign_in=unreachable");
            }
        }).Open().Produces(302).ProducesProblem(404).WithSummary("Go to the sign-in page of the company").WithDescription("Comes back to returnTo, a path of the console, with a session cookie.");
        session.MapPost("/end", async (HttpContext h, StaffSessions sessions, ShopAccounts accounts, CancellationToken ct) =>
        {
            if (!IsFromOwnPage(h.Request)) throw new DomainException(403, "cross_site_request", "A signed-in browser may only change something from a page of this console.");
            var idToken = h.Request.Cookies[Cookie] is { } token ? await sessions.CloseAsync(token, h.TraceIdentifier) : null;
            h.Response.Cookies.Delete(Cookie, CookieOptions);
            if (h.Request.Cookies[ShopEndpoints.Cookie] is { } shopToken)
            {
                await accounts.SignOutAsync(shopToken);
                h.Response.Cookies.Delete(ShopEndpoints.Cookie, ShopEndpoints.CookieFor(h));
            }
            // Whoever only had a session of a shop was never at the company's sign-in page.
            if (!sso.Enabled || h.Request.Cookies[Cookie] is null) return new SignedOut(null);
            // Otherwise the next click on "sign in" would let whoever sits here in without a question.
            try
            {
                var provider = await h.RequestServices.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(Scheme).ConfigurationManager!.GetConfigurationAsync(ct);
                return new SignedOut(string.IsNullOrEmpty(provider.EndSessionEndpoint) ? null
                    : $"{provider.EndSessionEndpoint}?client_id={Uri.EscapeDataString(sso.ClientId)}&post_logout_redirect_uri={Uri.EscapeDataString($"{h.Request.Scheme}://{h.Request.Host}/")}{(idToken is null ? "" : $"&id_token_hint={Uri.EscapeDataString(idToken)}")}");
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or HttpRequestException) { return new SignedOut(null); }
        }).Open().ProducesProblem(403).WithSummary("End this session").WithDescription("Send the browser to provider_sign_out_url as well, if there is one. Works for a session that has already run out, because the one at the provider may not have.");

        var staff = app.MapGroup("/v1/admin/staff").WithTags("Access");
        staff.MapGet("/", (StaffSessions s, CancellationToken ct) => s.ListAsync(ct)).Roles(Roles.Operator, Roles.Approver, Roles.Auditor).WithSummary("List everyone who has signed in with a company account");
        staff.MapPost("/{id:guid}/disable", async (Guid id, ReasonRequest body, HttpContext h, StaffSessions s) => { await s.SetDisabledAsync(h.Actor(), id, true, body.Reason); return Results.NoContent(); })
            .Roles(Roles.Approver).ProducesProblem(404).ProducesProblem(422).WithSummary("Lock a person out and end their sessions at once");
        staff.MapPost("/{id:guid}/enable", async (Guid id, ReasonRequest body, HttpContext h, StaffSessions s) => { await s.SetDisabledAsync(h.Actor(), id, false, body.Reason); return Results.NoContent(); })
            .Roles(Roles.Approver).ProducesProblem(404).ProducesProblem(422).WithSummary("Let a person sign in again");
    }

    /// <summary>
    /// A cookie travels with every request to us, also with one that another site caused. SameSite=Strict stops that in current browsers,
    /// and this is the second lock: whatever changes something must come from a page of ours.
    /// </summary>
    public static bool IsFromOwnPage(HttpRequest request)
    {
        if (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method)) return true;
        if (request.Headers.TryGetValue("Sec-Fetch-Site", out var site)) return site == "same-origin";
        return Uri.TryCreate(request.Headers.Origin, UriKind.Absolute, out var origin) && origin.Scheme == request.Scheme && string.Equals(origin.Authority, request.Host.Value, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class OwnSession(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory log, UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, log, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());
    }

    private sealed class KeysInDatabase(Db db) : IXmlRepository
    {
        public IReadOnlyCollection<XElement> GetAllElements() => [.. db.QueryAsync<string>("select xml from ops.data_protection_key").GetAwaiter().GetResult().Select(x => XElement.Parse(x))];
        public void StoreElement(XElement element, string friendlyName) =>
            db.ExecuteAsync("insert into ops.data_protection_key (name, xml) values (@friendlyName, @Xml) on conflict do nothing", new { friendlyName, Xml = element.ToString(SaveOptions.DisableFormatting) }).GetAwaiter().GetResult();
    }
}
