using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Pse.Tools;

/// <summary>Turns the raw files of every load run in out/bench into tables. Reads files only, so it can be repeated on the committed raw data.</summary>
public static class BenchReport
{
    private const double TargetMs = 500;

    public static int Write(Lab lab)
    {
        var folder = lab.OutDirectory("bench");
        var runs = Directory.GetFiles(folder, "*-k6.json").Select(f => Run.Read(folder, Path.GetFileName(f)[..^"-k6.json".Length])).OrderBy(r => r.Group, StringComparer.Ordinal).ThenBy(r => r.Rate).ThenBy(r => r.Name, StringComparer.Ordinal).ToList();
        if (runs.Count == 0) throw new LabException("no load runs in out/bench");
        var text = new StringBuilder("## Every run\n\nTimes in ms. *Total* is what the client waited; *own* leaves out the wait for the simulated provider. CPU is the average in percent of one core.\n\n"
            + "| Run | Flows done / due | Accepted requests/s | Journals/s | Total p50 | Total p95 | Total p99 | Own p95 | Own p99 | Other containers' CPU | Target |\n|---|--:|--:|--:|--:|--:|--:|--:|--:|--:|---|\n");
        foreach (var r in runs)
            text.Append(CultureInfo.InvariantCulture, $"| {r.Name} | {r.Flows} / {r.Due} | {r.Accepted / r.Seconds:0.0} | {r.JournalsPerSecond:0.0} | {r.Total.P50:0} | {r.Total.P95:0} | {r.Total.P99:0} | {r.Own.P95:0} | {r.Own.P99:0} | {r.Cpu("others"):0} | {r.Verdict} |\n");

        text.Append("\n## What the system was doing\n\n*Lock waiters* is the average number of sessions waiting for a row lock, which equals seconds spent waiting per second. *To final* runs from the durable attempt to its final outcome. *Drain* is the time after the load until nothing was in flight.\n\n"
            + "| Run | Lock waiters | To final p50 | To final p95 | To final p99 | To final max | Oldest unpublished event (s) | Drain (s) | CPU db | CPU api | CPU worker | CPU provider | Memory db / api / worker (MiB) | Duplicate captures | Broken invariants |\n|---|--:|--:|--:|--:|--:|--:|--:|--:|--:|--:|--:|--:|--:|--:|\n");
        foreach (var r in runs)
            text.Append(CultureInfo.InvariantCulture, $"| {r.Name} | {r.LockWaiters:0.00} | {r.Final("p50")} | {r.Final("p95")} | {r.Final("p99")} | {r.Final("max")} | {r.OldestEvent:0.0} | {r.After.GetProperty("drain_seconds")} | {r.Cpu("db-1"):0} | {r.Cpu("api-1"):0} | {r.Cpu("worker-1"):0} | {r.Cpu("provider-1"):0} | {r.Memory("db-1"):0} / {r.Memory("api-1"):0} / {r.Memory("worker-1"):0} | {r.After.GetProperty("duplicate_captures")} | {r.After.GetProperty("invariant_violations")} |\n");

        text.Append("\n## By operation\n\nMedian over the runs of each kind.\n\n| Runs | Operation | Requests | Total p50 | Total p95 | Total p99 | Own p95 | Own p99 |\n|---|---|--:|--:|--:|--:|--:|--:|\n");
        foreach (var group in runs.GroupBy(r => r.Group))
            foreach (var op in group.First().Ops.Keys)
            {
                var all = group.Where(r => r.Ops.ContainsKey(op)).Select(r => r.Ops[op]).ToList();
                double Median(Func<Operation, double> pick) => all.Select(pick).Order().ElementAt(all.Count / 2);
                text.Append(CultureInfo.InvariantCulture, $"| {group.Key} | {op} | {all.Sum(o => o.Count)} | {Median(o => o.Total.P50):0} | {Median(o => o.Total.P95):0} | {Median(o => o.Total.P99):0} | {Median(o => o.Own.P95):0} | {Median(o => o.Own.P99):0} |\n");
            }
        File.WriteAllText(Path.Combine(folder, "report.md"), text.ToString());
        Console.WriteLine($"{runs.Count} runs summarised in out/bench/report.md, {runs.Count(r => r.Verdict == "met")} met the target");
        return 0;
    }

    private sealed record Percentiles(double P50, double P95, double P99)
    {
        public static Percentiles Read(JsonElement e) => new(e.GetProperty("med").GetDouble(), e.GetProperty("p(95)").GetDouble(), e.GetProperty("p(99)").GetDouble());
    }

    private sealed record Operation(long Count, Percentiles Total, Percentiles Own);

    private sealed record Run(string Name, string Group, int Rate, double Seconds, long Flows, long Due, long Accepted, long Unexpected, Percentiles Total, Percentiles Own, Dictionary<string, Operation> Ops,
        double LockWaiters, double OldestEvent, double JournalsPerSecond, JsonElement After, List<string[]> Containers)
    {
        /// <summary>Slow answers, flows that could not start or finish in time, and wrong answers all miss the target.</summary>
        public string Verdict => Unexpected > 0 ? "**errors**" : Flows < Due * 0.99 ? "**missed: flows**" : Total.P95 >= TargetMs ? "**missed: p95**" : "met";
        public string Final(string key) => After.GetProperty("attempt_ms").GetProperty(key).ToString();
        public double Cpu(string container) => Containers.Where(c => c[1] == container).Select(c => Number(c[2])).DefaultIfEmpty(0).Average();
        public double Memory(string container) => Containers.Where(c => c[1] == container).Select(c => Mebibytes(c[3])).DefaultIfEmpty(0).Max();

        public static Run Read(string folder, string name)
        {
            JsonElement Load(string suffix) => JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, name + suffix))).RootElement;
            List<string[]> Rows(string suffix) => [.. File.ReadLines(Path.Combine(folder, name + suffix)).Select(l => l.Split(','))];
            var (k6, samples) = (Load("-k6.json"), Rows("-db.csv")[1..]);
            var wall = (Number(samples[^1][0]) - Number(samples[0][0])) / 1000;
            return new Run(name, name[..name.LastIndexOf('-')], k6.GetProperty("rate").GetInt32(), k6.GetProperty("seconds").GetDouble(), k6.GetProperty("flows").GetInt64(), k6.GetProperty("flows_due").GetInt64(),
                k6.GetProperty("accepted").GetInt64(), k6.GetProperty("unexpected").GetInt64(), Percentiles.Read(k6.GetProperty("all").GetProperty("total")), Percentiles.Read(k6.GetProperty("all").GetProperty("own")),
                k6.GetProperty("ops").EnumerateObject().Where(o => o.Value.GetProperty("count").GetInt64() > 0).ToDictionary(o => o.Name, o => new Operation(o.Value.GetProperty("count").GetInt64(), Percentiles.Read(o.Value.GetProperty("total")), Percentiles.Read(o.Value.GetProperty("own")))),
                samples.Average(s => Number(s[1])), samples.Max(s => Number(s[6])), (Number(samples[^1][7]) - Number(samples[0][7])) / wall, Load("-after.json"), Rows("-containers.csv"));
        }

        private static double Number(string s) => double.Parse(s, CultureInfo.InvariantCulture);

        private static double Mebibytes(string s)
        {
            var used = s.Split('/')[0].Trim();
            return used.EndsWith("GiB", StringComparison.Ordinal) ? Number(used[..^3]) * 1024 : used.EndsWith("MiB", StringComparison.Ordinal) ? Number(used[..^3]) : 0;
        }
    }
}
