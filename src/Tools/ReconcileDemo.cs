using System.Diagnostics;
using System.Text;
using Pse.Shared;

namespace Pse.Tools;

/// <summary>
/// Plants known errors in a provider statement, imports it like any other file and grades the cases that were opened.
/// The list of planted errors never reaches the API.
/// </summary>
public static class ReconcileDemo
{
    private sealed record Case(string ProviderRef, string Kind, DateTime CreatedAt);

    public static async Task<int> RunAsync(Lab lab)
    {
        var (payments, errors, seed) = (lab.Number("payments", 200), lab.Number("errors", 24), lab.Number("seed", 7));
        if (payments > 0)
        {
            // Report earlier activity first, so the graded statement holds only this run's operations.
            await lab.Quiet();
            var earlier = await lab.CutStatement(0, 1);
            if (earlier.Lines > 0) (await lab.Import(earlier)).Expect(201);
            var random = new Random(seed);
            var plan = Enumerable.Range(0, payments).Select(i => (Amount: random.NextInt64(1_000, 500_000), Refund: random.Next(4) == 0, Merchant: i % 2 == 0 ? "Mango Stall" : "Noodle Bar")).ToArray();
            await Parallel.ForEachAsync(plan, new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (p, _) =>
            {
                var user = lab.As(p.Merchant);
                var id = await user.Captured("reconciliation demo", p.Amount);
                if (p.Refund) (await user.Do(id, "refunds", new { amount_minor = p.Amount / 3 })).Expect(200, 201, 202);
            });
        }
        await lab.Quiet(300);

        var statement = await lab.CutStatement(errors, seed);
        if (statement.Lines == 0) throw new LabException("the provider has nothing to report; use --payments");
        var known = (await Cases(lab)).ToHashSet();
        var watch = Stopwatch.StartNew();
        var import = (await lab.Import(statement)).Expect(201);
        watch.Stop();
        var opened = (await Cases(lab)).Where(c => !known.Contains(c)).Select(c => (c.ProviderRef, c.Kind)).ToList();
        var planted = statement.Truth.Select(t => (t.ProviderRef, Kind: t.CaseKind)).ToList();

        var kinds = planted.Concat(opened).Select(x => x.Kind).Distinct().Order(StringComparer.Ordinal).ToArray();
        var rows = kinds.Select(k =>
        {
            var (truth, found) = (planted.Where(x => x.Kind == k).ToHashSet(), opened.Where(x => x.Kind == k).ToHashSet());
            return (Kind: k, Planted: truth.Count, Opened: found.Count, Tp: truth.Intersect(found).Count(), Fp: found.Except(truth).Count(), Fn: truth.Except(found).Count());
        }).ToArray();
        var (tp, fp, fn) = (rows.Sum(r => r.Tp), rows.Sum(r => r.Fp), rows.Sum(r => r.Fn));
        await lab.RequireSoundBooks();

        var report = new StringBuilder($"""
            # Reconciliation report

            Synthetic statement `{statement.BatchRef}`, seed {seed}.

            | | |
            |---|---|
            | Statement lines | {statement.Lines} |
            | Planted errors | {errors} |
            | Expected cases (planted plus their knock-on effects) | {planted.Count} |
            | Lines matched | {import.Long("matched")} |
            | Import, match and book | {watch.ElapsedMilliseconds} ms |
            | True positives / false positives / false negatives | {tp} / {fp} / {fn} |
            | Ledger invariants afterwards | all hold |

            | Case | Expected | Opened | TP | FP | FN |
            |---|--:|--:|--:|--:|--:|

            """);
        foreach (var r in rows) report.Append($"| {r.Kind} | {r.Planted} | {r.Opened} | {r.Tp} | {r.Fp} | {r.Fn} |\n");
        var folder = lab.OutDirectory("reconciliation");
        await File.WriteAllTextAsync(Path.Combine(folder, "statement.csv"), statement.Csv);
        await File.WriteAllTextAsync(Path.Combine(folder, "expected-cases.json"), Json.Write(statement.Truth));
        await File.WriteAllTextAsync(Path.Combine(folder, "report.md"), report.ToString());
        Console.WriteLine(report);
        Console.WriteLine("Files: out/reconciliation/statement.csv, expected-cases.json, report.md");
        return fp + fn == 0 ? 0 : 1;
    }

    private static async Task<List<Case>> Cases(Lab lab) => Json.Read<List<Case>>((await lab.As("operator").Get("/v1/admin/reconciliation/cases?limit=1000")).Expect(200).Raw);
}
