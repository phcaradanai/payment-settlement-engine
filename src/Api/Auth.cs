using System.Threading.RateLimiting;
using Pse.Payments;
using Pse.Shared;

namespace Pse.Api;

public sealed record RequiredRoles(string[] Roles);

/// <summary>Requests per second: one budget per merchant or staff member once the key is verified, and a wider one per address before that.</summary>
public sealed class RateLimits(int perSecond, int perAddress)
{
    public int PerAddress => perAddress;

    // By merchant and not by key, so rotating keys does not buy a fresh budget.
    private readonly PartitionedRateLimiter<Actor> callers = PartitionedRateLimiter.Create<Actor, string>(a => Partition(a.MerchantId?.ToString() ?? $"{a.Role}:{a.Name}", perSecond));
    public bool Allows(Actor actor) => callers.AttemptAcquire(actor).IsAcquired;

    public static RateLimitPartition<string> Partition(string key, int perSecond) => RateLimitPartition.GetTokenBucketLimiter(key,
        _ => new TokenBucketRateLimiterOptions { TokenLimit = perSecond * 2, TokensPerPeriod = perSecond, ReplenishmentPeriod = TimeSpan.FromSeconds(1), QueueLimit = 0 });
}

/// <summary>
/// Authenticates everything under /v1 unless the endpoint opts out, then checks the role the endpoint asks for.
/// An endpoint that forgets to declare its roles is closed, not open.
/// </summary>
public sealed class AuthMiddleware(RequestDelegate next, AccessService access, RateLimits limits)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var endpoint = context.GetEndpoint();
        if (!context.Request.Path.StartsWithSegments("/v1") || endpoint is null || endpoint.Metadata.GetMetadata<OpenEndpoint>() is not null) { await next(context); return; }

        var header = context.Request.Headers.Authorization.ToString();
        var token = header.StartsWith("Bearer ", StringComparison.Ordinal) ? header[7..].Trim() : null;
        var (actor, failure) = await access.AuthenticateAsync(token, context.TraceIdentifier, context.RequestAborted);
        if (actor is null)
        {
            if (failure == AccessService.Failure.Unknown) Telemetry.AuthFailures.Add(1, new KeyValuePair<string, object?>("reason", "unknown"));
            context.Response.Headers.WWWAuthenticate = "Bearer";
            // The same answer for every reason: do not tell a stranger which keys once existed.
            await ApiApp.WriteProblemAsync(context, 401, "unauthenticated", "A valid API key is required.");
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

public sealed class OpenEndpoint;

public static class AuthExtensions
{
    public static T Roles<T>(this T builder, params string[] roles) where T : IEndpointConventionBuilder { builder.WithMetadata(new RequiredRoles(roles)); return builder; }
    public static T Open<T>(this T builder) where T : IEndpointConventionBuilder { builder.WithMetadata(new OpenEndpoint()); return builder; }
    public static Actor Actor(this HttpContext context) => (Actor)context.Items[typeof(Actor)]!;
}
