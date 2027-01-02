using Pse.Composition;
using Pse.Payments;
using Pse.Settlement;
using Pse.Shared;

namespace Pse.Worker;

public sealed class WorkerOptions
{
    public int PollMs { get; set; } = 200;
    public int SampleSeconds { get; set; } = 15;
    /// <summary>Full re-check of every invariant. It reads the whole ledger, so it is not free. 0 turns it off.</summary>
    public int VerifySeconds { get; set; } = 60;
    public int IdempotencyRetentionHours { get; set; } = 72;
    /// <summary>For published events, their inbox marks, delivered notifications and handled webhooks. Keep it longer than Kafka keeps messages (7 days by default): the inbox is what recognises a replay.</summary>
    public int EventRetentionDays { get; set; } = 30;
    /// <summary>Comma separated Kafka brokers. Empty delivers outbox events in-process, for tests and minimal setups.</summary>
    public string Brokers { get; set; } = "";
    public string Topic { get; set; } = "pse.events";
    /// <summary>Copies of the topic when it has to be created. With 3 or more, two of them must have an event before it counts as sent.</summary>
    public short TopicReplicas { get; set; } = 1;
    /// <summary>Handed to the Kafka client as they are, for TLS and credentials: security.protocol, sasl.mechanism, sasl.username, sasl.password, ssl.ca.location.</summary>
    public Dictionary<string, string> Kafka { get; set; } = [];
}

public static class WorkerApp
{
    public static WebApplication Build(string[] args, Action<WebApplicationBuilder>? configure = null)
    {
        var builder = WebApplication.CreateBuilder(args);
        configure?.Invoke(builder);
        builder.Configuration.AddPseSecrets();
        ProductionRules.Require(builder.Configuration, builder.Environment.EnvironmentName, ProductionRules.Part.Worker);
        var options = builder.Configuration.GetSection("Worker").Get<WorkerOptions>() ?? new WorkerOptions();
        builder.AddPseTelemetry("worker");
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning).AddFilter("System.Net.Http", LogLevel.Warning);
        builder.Services.AddPseCore(builder.Configuration);
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton<NotificationFanout>();
        builder.Services.AddSingleton<NotificationSender>();
        builder.Services.AddSingleton<OutboxRelay>();
        builder.Services.AddSingleton<OpsSampler>();
        builder.Services.AddSingleton<Retention>();
        if (options.Brokers.Length > 0)
        {
            builder.Services.AddSingleton<IEventBus, KafkaBus>();
            builder.Services.AddHostedService<KafkaConsumer>();
        }
        else builder.Services.AddSingleton<IEventBus, InProcessBus>();

        var poll = TimeSpan.FromMilliseconds(options.PollMs);
        Loop(builder, "webhooks", poll, (s, ct) => s.GetRequiredService<WebhookInbox>().ProcessAsync(100, ct));
        Loop(builder, "recovery", poll, (s, ct) => s.GetRequiredService<AttemptEngine>().RecoverAsync(50, ct));
        Loop(builder, "sales", TimeSpan.FromSeconds(1), async (s, ct) => { await s.GetRequiredService<SaleService>().FinishAsync(ct); return 0; });
        Loop(builder, "settlement", poll, async (s, ct) => await s.GetRequiredService<SettlementService>().ExecuteNextAsync(ct) ? 1 : 0);
        Loop(builder, "outbox", poll, (s, ct) => s.GetRequiredService<OutboxRelay>().RelayAsync(500, ct));
        Loop(builder, "notifications", poll, (s, ct) => s.GetRequiredService<NotificationSender>().SendDueAsync(100, ct));
        Loop(builder, "sampler", TimeSpan.FromSeconds(options.SampleSeconds), async (s, ct) => { await s.GetRequiredService<OpsSampler>().SampleAsync(ct); return 0; });
        Loop(builder, "retention", TimeSpan.FromMinutes(10), (s, ct) => s.GetRequiredService<Retention>().PurgeAsync(ct));
        if (options.VerifySeconds > 0)
            Loop(builder, "verify", TimeSpan.FromSeconds(options.VerifySeconds), async (s, ct) => { await s.GetRequiredService<OpsSampler>().VerifyAsync(ct); return 0; });

        var app = builder.Build();
        app.MapGet("/health", () => "ok");
        return app;
    }

    private static void Loop(WebApplicationBuilder builder, string name, TimeSpan idle, Func<IServiceProvider, CancellationToken, Task<int>> work) =>
        builder.Services.AddSingleton<IHostedService>(s => new LoopService(name, idle, ct => work(s, ct), s.GetRequiredService<ILogger<LoopService>>()));
}

/// <summary>Repeats one unit of work. Keeps going while there is something to do, then waits. An error never ends the loop.</summary>
public sealed class LoopService(string name, TimeSpan idle, Func<CancellationToken, Task<int>> work, ILogger<LoopService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var failures = 0;
        while (!stop.IsCancellationRequested)
        {
            var done = 0;
            try { done = await work(stop); failures = 0; }
            catch (Exception) when (stop.IsCancellationRequested) { return; }
            catch (Exception e) { failures++; log.LogError(e, "{Loop} failed {Failures} time(s) in a row", name, failures); }
            if (done > 0) continue;
            var wait = failures == 0 ? idle : TimeSpan.FromSeconds(Math.Min(15, Math.Max(idle.TotalSeconds, 0.5 * failures)));
            try { await Task.Delay(wait, stop); } catch (OperationCanceledException) { return; }
        }
    }
}
