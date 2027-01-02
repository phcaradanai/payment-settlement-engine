using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using Pse.Composition;
using Pse.Payments;
using Pse.Shared;

namespace Pse.Api;

public sealed class SandboxOptions
{
    public sealed class Persona { public string Name { get; set; } = ""; public string Role { get; set; } = ""; public string Token { get; set; } = ""; public string? Category { get; set; } }
    /// <summary>Turns on the demo sign-in list and the "ask the simulator for a statement" helper. Refused in Production.</summary>
    public bool Enabled { get; set; }
    public Persona[] Personas { get; set; } = [];
}

public static partial class ApiApp
{
    public static WebApplication Build(string[] args, Action<WebApplicationBuilder>? configure = null)
    {
        var builder = WebApplication.CreateBuilder(args);
        configure?.Invoke(builder);
        builder.Configuration.AddPseSecrets();
        ProductionRules.Require(builder.Configuration, builder.Environment.EnvironmentName, ProductionRules.Part.Api);
        var http = builder.Configuration.GetSection("Http").Get<HttpOptions>() ?? new HttpOptions();
        // A shop that only its own computer can reach has nobody on the way who could listen.
        var requireHttps = http.RequireHttps || (Installation.IsShop(builder.Environment.EnvironmentName) ? !Installation.IsOnlyThisComputer(builder.Configuration["AllowedHosts"]) : Installation.IsProduction(builder.Environment.EnvironmentName));
        var sandbox = builder.Configuration.GetSection("Sandbox").Get<SandboxOptions>() ?? new SandboxOptions();
        var limits = new RateLimits(builder.Configuration.GetValue("RateLimit:PerSecond", 50), builder.Configuration.GetValue("RateLimit:PerAddress", 1000), builder.Configuration.GetValue("RateLimit:SignInsPerMinute", 20));

        builder.WebHost.ConfigureKestrel(k => { k.Limits.MaxRequestBodySize = 11 * 1024 * 1024; k.AddServerHeader = false; });
        builder.AddPseTelemetry("api");
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning).AddFilter("System.Net.Http", LogLevel.Warning);
        builder.Services.AddPseCore(builder.Configuration);
        builder.Services.AddSingleton(sandbox);
        builder.Services.AddHttpClient("simulator");
        var sso = builder.Configuration.GetSection("Sso").Get<SsoOptions>() ?? new SsoOptions();
        StaffSignIn.Add(builder.Services, sso);
        builder.Services.AddOpenApi("v1");
        builder.Services.AddProblemDetails();
        builder.Services.ConfigureHttpJsonOptions(o =>
        {
            o.SerializerOptions.PropertyNamingPolicy = Json.Options.PropertyNamingPolicy;
            // A misspelled field in a payment request must be an error, not a silently ignored amount.
            o.SerializerOptions.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
            // The same for a missing one. Without this, a merchant created without fee_bps would pay no fee.
            // In a request type, "= null" therefore means "may be left out", and the OpenAPI file says the same.
            o.SerializerOptions.RespectRequiredConstructorParameters = true;
            o.SerializerOptions.NumberHandling = JsonNumberHandling.Strict;
        });
        // Otherwise only the Development environment says what is wrong with a body, and everyone else gets an empty 400.
        builder.Services.Configure<RouteHandlerOptions>(o => o.ThrowOnBadRequest = true);
        builder.Services.AddSingleton(limits);
        builder.Services.AddRateLimiter(o =>
        {
            o.OnRejected = async (context, _) => await RejectAsync(context.HttpContext, context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var wait) ? wait : TimeSpan.Zero);
            o.AddPolicy(RateLimits.SignIn, context => limits.SignIns(context.Connection.RemoteIpAddress));
            // Before the key is checked, only the address is known for certain. A limit per claimed key would let a stranger use up
            // someone else's, or escape it by inventing new ones. The provider's webhooks are signed and not limited here.
            o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                !context.Request.Path.StartsWithSegments("/v1") || context.Request.Path.StartsWithSegments("/v1/webhooks")
                    ? RateLimitPartition.GetNoLimiter("open")
                    : RateLimits.Partition(RateLimits.NameOf(context.Connection.RemoteIpAddress), limits.PerAddress));
        });

        var app = builder.Build();
        if (http.TrustedProxies.Length > 0)
        {
            // Without a list, anyone could name an address of their choice and get a fresh rate limit with every request.
            var forwarded = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto, ForwardLimit = 1 };
            forwarded.KnownIPNetworks.Clear();
            forwarded.KnownProxies.Clear();
            foreach (var network in http.TrustedProxies) forwarded.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
            app.UseForwardedHeaders(forwarded);
        }
        app.Use((context, next) =>
        {
            var provider = Telemetry.TrackProviderWait();
            // Set when the response starts: the exception handler clears earlier headers, and errors need these too.
            context.Response.OnStarting(() =>
            {
                var headers = context.Response.Headers;
                headers["X-Request-Id"] = context.TraceIdentifier;
                if (provider.Value > 0) headers["Server-Timing"] = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"provider;dur={provider.Value:0.0}");
                headers.XContentTypeOptions = "nosniff";
                headers["Referrer-Policy"] = "no-referrer";
                headers["Cross-Origin-Opener-Policy"] = "same-origin";
                if (requireHttps && context.Request.IsHttps) headers.StrictTransportSecurity = "max-age=31536000; includeSubDomains";
                headers.ContentSecurityPolicy = "default-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
                if (context.Request.Path.StartsWithSegments("/v1") && headers.CacheControl.Count == 0) headers.CacheControl = "no-store";
                return Task.CompletedTask;
            });
            return next(context);
        });
        // The handler logs what is our fault. The framework would log every refused request as a crash, with its stack trace.
        app.UseExceptionHandler(new ExceptionHandlerOptions { ExceptionHandler = HandleErrorAsync, SuppressDiagnosticsCallback = _ => true });
        // Refused and not redirected: whoever sent a key in the clear has to notice.
        if (requireHttps) app.Use((context, next) => context.Request.IsHttps || context.Request.Path.StartsWithSegments("/health") ? next(context)
            : WriteProblemAsync(context, 403, "https_required", "Use https. If a key was sent with this request, replace it."));
        app.UseDefaultFiles();
        app.UseStaticFiles();
        app.UseRouting();
        // Console routes live in the browser. This is middleware and not MapFallback on purpose: a catch-all endpoint
        // competes with API routes and wins for a POST without a body, turning it into a 404.
        app.Use(async (context, next) =>
        {
            var path = context.Request.Path;
            var isPage = context.GetEndpoint() is null && HttpMethods.IsGet(context.Request.Method) && !path.StartsWithSegments("/v1") && !path.StartsWithSegments("/openapi") && !path.StartsWithSegments("/health") && !Path.HasExtension(path);
            var index = isPage ? app.Environment.WebRootFileProvider.GetFileInfo("index.html") : null;
            if (index is not { Exists: true }) { await next(); return; }
            context.Response.ContentType = "text/html; charset=utf-8";
            await context.Response.SendFileAsync(index);
        });
        app.UseRateLimiter();
        if (sso.Enabled) app.UseAuthentication(); // Only for the way back from the company's sign-in page.
        app.UseMiddleware<AuthMiddleware>();

        app.MapGet("/health/live", () => "ok").ExcludeFromDescription();
        // Not ready before the database is reachable and has the tables this build was written for.
        var readiness = new Readiness(app.Services.GetRequiredService<Db>());
        app.MapGet("/health/ready", async () => await readiness.IsReadyAsync() ? Results.Ok("ok") : Results.Text("waiting for migrations", statusCode: 503)).ExcludeFromDescription();
        app.MapOpenApi();
        MerchantEndpoints.Map(app);
        ShopEndpoints.Map(app);
        AdminEndpoints.Map(app);
        StaffSignIn.Map(app, sso, app.Services.GetRequiredService<AccessOptions>(), app.Services.GetRequiredService<ProviderOptions>(), app.Services.GetRequiredService<ShopOptions>());
        SandboxEndpoints.Map(app, sandbox);
        return app;
    }

    private static async Task HandleErrorAsync(HttpContext context)
    {
        var error = context.Features.Get<IExceptionHandlerFeature>()!.Error;
        var (status, code, detail) = error switch
        {
            DomainException e => (e.Status, e.Code, e.Message),
            BadHttpRequestException e => (e.StatusCode, "invalid_request", e.InnerException is JsonException json ? Explain(json) : e.Message),
            PostgresException { SqlState: PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.LockNotAvailable } => (409, "concurrent_change", "Another request changed the same record. Read it again and retry."),
            // The database refused the statement itself, which is our bug. Calling it "temporary" would invite endless retries.
            PostgresException { IsTransient: false, SqlState: not PostgresErrorCodes.FeatureNotSupported } e when !e.SqlState.StartsWith("57", StringComparison.Ordinal) => (500, "internal_error", "Something went wrong and nothing was changed. Retrying will not help until it is fixed."),
            NpgsqlException => (503, "temporarily_unavailable", "The outcome of this request is not known. Retry with the same Idempotency-Key."),
            _ => (500, "internal_error", "Something went wrong. Retry with the same Idempotency-Key."),
        };
        if (status >= 500) context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Pse.Api").LogError(error, "Request {RequestId} failed", context.TraceIdentifier);
        await WriteProblemAsync(context, status, code, detail);
    }

    /// <summary>Names the field that is wrong. The library's own message also names our classes, so only the field is passed on.</summary>
    private static string Explain(JsonException error)
    {
        if (MissingFields().Match(error.Message) is { Success: true } missing) return $"The JSON body is missing {missing.Groups[1].Value}.";
        if (UnknownField().Match(error.Message) is { Success: true } unknown) return $"The JSON body has the unknown field {unknown.Groups[1].Value}.";
        if (error.InnerException is JsonException) return "The body is not valid JSON."; // The reader gave up, not one of our fields.
        return error.Path is { Length: > 1 } path ? $"The JSON body has a wrong value at {path}." : "The body is not valid JSON.";
    }
    [GeneratedRegex(@"missing required properties including: (.+)\.$")] private static partial Regex MissingFields();
    [GeneratedRegex(@"^The JSON property ('.+?') could not be mapped")] private static partial Regex UnknownField();

    public static Task RejectAsync(HttpContext context, TimeSpan wait = default)
    {
        context.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return WriteProblemAsync(context, 429, "rate_limited", "Too many requests. Wait and retry with the same Idempotency-Key.");
    }

    public static Task WriteProblemAsync(HttpContext context, int status, string code, string detail)
    {
        context.Response.StatusCode = status;
        return context.Response.WriteAsJsonAsync(new ProblemDetails
        {
            Status = status, Title = code, Detail = detail, Type = "about:blank", Extensions = { ["code"] = code, ["request_id"] = context.TraceIdentifier },
        }, (JsonSerializerOptions?)null, "application/problem+json");
    }
}
