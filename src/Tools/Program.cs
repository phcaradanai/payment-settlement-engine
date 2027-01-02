using Microsoft.Extensions.Configuration;
using Pse.Composition;
using Pse.Tools;

var config = new ConfigurationBuilder().AddEnvironmentVariables().AddPseSecrets().AddCommandLine([.. args.Skip(1)]).Build();
var lab = new Lab(config);
try
{
    ProductionRules.Require(config, Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? "Production", ProductionRules.Part.Tools);
    return args.FirstOrDefault() switch
    {
        "migrate" => await Setup.MigrateAsync(lab),
        "setup" => await Setup.RunAsync(lab),
        "shop-password" => await Setup.ShopPasswordAsync(lab),
        "demo" => await Demo.RunAsync(lab),
        "reconcile-demo" => await ReconcileDemo.RunAsync(lab),
        "fault-demo" => await FaultDemo.RunAsync(lab),
        "broker-down" => await FaultDemo.BrokerDownAsync(lab),
        "broker-back" => await FaultDemo.BrokerBackAsync(lab),
        "smoke" => await Demo.SmokeAsync(lab),
        "verify" => await Setup.VerifyAsync(lab),
        "pitr-load" => await PitrDrill.LoadAsync(lab),
        "pitr-compare" => await PitrDrill.CompareAsync(lab),
        "rehearsal-prepare" => Rehearsal.Prepare(),
        "rehearsal-check" => await Rehearsal.CheckAsync(lab),
        "bench-seed" => await Bench.SeedAsync(lab),
        "bench-sample" => await Bench.SampleAsync(lab),
        "bench-drain" => await Bench.DrainAsync(lab),
        "bench-queries" => await Bench.QueriesAsync(lab),
        "bench-report" => BenchReport.Write(lab),
        _ => Usage(),
    };
}
catch (Exception e) when (e is LabException or InvalidOperationException) { Console.Error.WriteLine($"FAILED: {e.Message}"); return 1; }

static int Usage()
{
    Console.Error.WriteLine("""
        Commands
          migrate          apply migrations and nothing else, for a real installation
          setup            apply migrations, create the demo merchants and sign-ins
          shop-password    --login NAME   a new password for somebody of a shop who forgot theirs
          demo             create synthetic activity through the public API
          smoke            one payment from creation to refund, then check the books
          reconcile-demo   [--payments 200] [--errors 24] [--seed 7]  plant statement errors and grade the reconciler
          fault-demo       duplicates, races, timeouts, declines and access checks against the running system
          broker-down, broker-back   the two halves of the broker outage drill
          pitr-load, pitr-compare   used by the point-in-time recovery drill
          rehearsal-prepare, rehearsal-check   the two halves of the production drill
          verify           re-check every ledger invariant, exit code 1 if one is broken
          bench-seed, bench-sample, bench-drain, bench-queries, bench-report   used by the load test
        """);
    return 2;
}
