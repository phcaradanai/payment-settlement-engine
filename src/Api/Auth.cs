using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;
using Pse.Payments;
using Pse.Shared;

namespace Pse.Api;

public sealed record RequiredRoles(string[] Roles);

/// <summary>Requests per second: one budget per merchant or staff member once the key is verified, and a wider one per address before that.</summary>
/// <param name="signIns">Passwords that one address may try in a minute, whichever names it tries them with.</param>
public sealed class RateLimits(int perSecond, int perAddress, int signIns)
{
    public const string SignIn = "sign-in";
    public int PerAddress => perAddress;
    public RateLimitPartition<string> SignIns(IPAddress? address) => RateLimitPartition.GetTokenBucketLimiter(NameOf(address),
        _ => new TokenBucketRateLimiterOptions { TokenLimit = signIns, TokensPerPeriod = 1, ReplenishmentPeriod = TimeSpan.FromMinutes(1) / signIns, QueueLimit = 0 });

    // By merchant and not by key, so rotating keys does not buy a fresh budget.
    private readonly PartitionedRateLimiter<Actor> callers = PartitionedRateLimiter.Create<Actor, string>(a => Partition(a.MerchantId?.ToString() ?? $"{a.Role}:{a.Name}", perSecond));
    public bool Allows(Actor actor) => callers.AttemptAcquire(actor).IsAcquired;

    /// <summary>An IPv6 customer gets at least a /64, which is more addresses than anyone could count. All of them are one caller.</summary>
    public static string NameOf(IPAddress? address)
    {
        if (address is null) return "unknown";
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        return address.AddressFamily == AddressFamily.InterNetworkV6 ? $"{new IPAddress([.. address.GetAddressBytes()[..8], .. new byte[8]])}/64" : address.ToString();
    }

    public static RateLimitPartition<string> Partition(string key, int perSecond) => RateLimitPartition.GetTokenBucketLimiter(key,
        _ => new TokenBucketRateLimiterOptions { TokenLimit = perSecond * 2, TokensPerPeriod = perSecond, ReplenishmentPeriod = TimeSpan.FromSeconds(1), QueueLimit = 0 });
}

/// <summary>
/// Authenticates everything under /v1 unless the endpoint opts out, then checks the role the endpoint asks for.
/// A merchant's server sends an API key. Staff have a session, see <see cref="StaffSignIn"/>, and so do the people of a shop, see <see cref="ShopAccounts"/>. A request with a key is judged by the key alone.
/// An endpoint that forgets to declare its roles is closed, not open.
/// </summary>
public sealed class AuthMiddleware(RequestDelegate next, AccessService access, StaffSessions sessions, ShopAccounts shops, RateLimits limits)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var endpoint = context.GetEndpoint();
        if (!context.Request.Path.StartsWithSegments("/v1") || endpoint is null || endpoint.Metadata.GetMetadata<OpenEndpoint>() is not null) { await next(context); return; }

        var header = context.Request.Headers.Authorization.ToString();
        var token = header.StartsWith("Bearer ", StringComparison.Ordinal) ? header[7..].Trim() : null;
        var (staff, shop) = header.Length == 0 ? (context.Request.Cookies[StaffSignIn.Cookie], context.Request.Cookies[ShopEndpoints.Cookie]) : (null, null);
        var hasSession = staff is not null || shop is not null;
        // The console asks for news all day. Only what a person did keeps a session open, or an abandoned screen would never lock.
        var byPerson = !HttpMethods.IsGet(context.Request.Method) || context.Request.Headers.ContainsKey(StaffSignIn.PersonHeader);
        var (actor, failure) = hasSession ? (null, AccessService.Failure.None) : await access.AuthenticateAsync(token, context.TraceIdentifier, context.RequestAborted);
        if (staff is not null) actor = await sessions.AuthenticateAsync(staff, byPerson, context.TraceIdentifier, context.RequestAborted);
        if (actor is null && shop is not null) actor = await shops.AuthenticateAsync(shop, byPerson, context.TraceIdentifier, context.RequestAborted);
        if (hasSession && !StaffSignIn.IsFromOwnPage(context.Request))
        {
            Telemetry.AuthFailures.Add(1, new KeyValuePair<string, object?>("reason", "cross_site"));
            await ApiApp.WriteProblemAsync(context, 403, "cross_site_request", "A signed-in browser may only change something from a page of this console.");
            return;
        }
        if (actor is null)
        {
            if (failure == AccessService.Failure.Unknown) Telemetry.AuthFailures.Add(1, new KeyValuePair<string, object?>("reason", "unknown"));
            context.Response.Headers.WWWAuthenticate = "Bearer";
            // The same answer for every reason: do not tell a stranger which keys once existed.
            await ApiApp.WriteProblemAsync(context, 401, "unauthenticated", "Sign in, or send a valid API key.");
            return;
        }
        if (!limits.Allows(actor)) { await ApiApp.RejectAsync(context); return; }
        var required = endpoint.Metadata.GetMetadata<RequiredRoles>();
        if (required is null || !required.Roles.Contains(actor.Role))
        {
            await access.DenyAsync(actor, "auth.role_denied", $"{context.Request.Method} {context.Request.Path}", $"needs {string.Join(" or ", required?.Roles ?? ["nobody"])}");
            await ApiApp.WriteProblemAsync(context, 403, "forbidden", "This credential does not have access.");
            return;
        }
        context.Items[typeof(Actor)] = actor;
        await next(context);
    }
}

/// <summary>The answer to "are you ready?". A stranger may ask it as often as they like, so everyone who asks within a second gets the same one.</summary>
public sealed class Readiness(Db db)
{
    private readonly Lock gate = new();
    private Task<bool> answer = Task.FromResult(false);
    private long askedAt = long.MinValue;

    public Task<bool> IsReadyAsync()
    {
        lock (gate)
        {
            if (answer.IsCompleted && (askedAt == long.MinValue || Environment.TickCount64 - askedAt >= 1000)) (answer, askedAt) = (AskAsync(), Environment.TickCount64);
            return answer;
        }
    }

    private async Task<bool> AskAsync()
    {
        using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        return await Migrator.IsCurrentAsync(db, patience.Token);
    }
}

public sealed class OpenEndpoint;

public static class AuthExtensions
{
    public static T Roles<T>(this T builder, params string[] roles) where T : IEndpointConventionBuilder { builder.WithMetadata(new RequiredRoles(roles)); return builder; }
    public static T Open<T>(this T builder) where T : IEndpointConventionBuilder { builder.WithMetadata(new OpenEndpoint()); return builder; }
    public static Actor Actor(this HttpContext context) => (Actor)context.Items[typeof(Actor)]!;
}
