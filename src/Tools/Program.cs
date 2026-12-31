using Microsoft.Extensions.Configuration;
using Pse.Tools;

var config = new ConfigurationBuilder().AddEnvironmentVariables().AddCommandLine([.. args.Skip(1)]).Build();
var lab = new Lab(config);
try
{
    return args.FirstOrDefault() switch
    {
        "setup" => await Setup.RunAsync(lab),
        "demo" => await Demo.RunAsync(lab),
        "reconcile-demo" => await ReconcileDemo.RunAsync(lab),
        "fault-demo" => await FaultDemo.RunAsync(lab),
        "broker-down" => await FaultDemo.BrokerDownAsync(lab),
        "broker-back" => await FaultDemo.BrokerBackAsync(lab),
        "smoke" => await Demo.SmokeAsync(lab),
        "verify" => await Setup.VerifyAsync(lab),
        "bench-seed" => await Bench.SeedAsync(lab),
        "bench-sample" => await Bench.SampleAsync(lab),
        "bench-drain" => await Bench.DrainAsync(lab),
        "bench-queries" => await Bench.QueriesAsync(lab),
        "bench-report" => BenchReport.Write(lab),
        _ => Usage(),
    };
}
catch (LabException e) { Console.Error.WriteLine($"FAILED: {e.Message}"); return 1; }

static int Usage()
{
    Console.Error.WriteLine("""
        Commands
          setup            apply migrations, create the demo merchants and sign-ins
          demo             create synthetic activity through the public API
          smoke            one payment from creation to refund, then check the books
          reconcile-demo   [--payments 200] [--errors 24] [--seed 7]  plant statement errors and grade the reconciler
          fault-demo       duplicates, races, timeouts, declines and access checks against the running system
          broker-down, broker-back   the two halves of the broker outage drill
          verify           re-check every ledger invariant, exit code 1 if one is broken
          bench-seed, bench-sample, bench-drain, bench-queries, bench-report   used by the load test
        """);
    return 2;
}
