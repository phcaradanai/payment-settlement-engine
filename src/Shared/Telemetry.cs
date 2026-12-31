using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Pse.Shared;

public static class Telemetry
{
    public const string Name = "Pse";
    public static readonly ActivitySource Source = new(Name);
    public static readonly Meter Meter = new(Name);

    public static readonly Counter<long> Outcomes = Meter.CreateCounter<long>("pse.provider.outcomes", description: "Provider outcomes applied, by operation and result");
    public static readonly Counter<long> Unknowns = Meter.CreateCounter<long>("pse.provider.unknown", description: "Provider calls whose outcome was not known when they returned");
    public static readonly Counter<long> Conflicts = Meter.CreateCounter<long>("pse.provider.conflicts", description: "Final outcomes that contradict a recorded one");
    public static readonly Counter<long> AuthFailures = Meter.CreateCounter<long>("pse.auth.failures", description: "Rejected credentials and forbidden requests, by reason");
    public static readonly Counter<long> Webhooks = Meter.CreateCounter<long>("pse.webhooks.received", description: "Inbound webhooks, by result");
    public static readonly Counter<long> Deliveries = Meter.CreateCounter<long>("pse.notifications.attempts", description: "Outbound notification attempts, by result");
    public static readonly Counter<long> Cases = Meter.CreateCounter<long>("pse.reconciliation.cases", description: "Reconciliation cases opened, by kind");
    public static readonly Histogram<double> ProviderCall = Meter.CreateHistogram<double>("pse.provider.duration", "ms", "Time spent waiting for the provider");

    private static readonly AsyncLocal<StrongBox<double>?> Waited = new();

    /// <summary>Starts adding up the time this request spends waiting for the provider, so it can be told apart from our own time.</summary>
    public static StrongBox<double> TrackProviderWait() => Waited.Value = new StrongBox<double>();

    public static void ProviderCalled(string operation, double milliseconds)
    {
        ProviderCall.Record(milliseconds, new KeyValuePair<string, object?>("operation", operation));
        if (Waited.Value is { } total) total.Value += milliseconds;
    }

    /// <summary>Exports only when OTEL_EXPORTER_OTLP_ENDPOINT is set, so a plain run has no telemetry dependency.</summary>
    public static void AddPseTelemetry(this IHostApplicationBuilder builder, string service)
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("OTEL_EXPORTER_OTLP_ENDPOINT"))) return;
        builder.Services.AddOpenTelemetry()
            .ConfigureResource(r => r.AddService(service, serviceNamespace: "pse"))
            .WithTracing(t => t.AddSource(Name)
                .AddAspNetCoreInstrumentation(o => o.Filter = c => !c.Request.Path.StartsWithSegments("/health"))
                .AddHttpClientInstrumentation().AddNpgsql())
            .WithMetrics(m => m.AddMeter(Name).AddAspNetCoreInstrumentation().AddHttpClientInstrumentation().AddRuntimeInstrumentation())
            .UseOtlpExporter();
    }
}
