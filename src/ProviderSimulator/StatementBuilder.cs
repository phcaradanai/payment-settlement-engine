namespace Pse.ProviderSimulator;

public sealed record SeededError(string ProviderRef, string CaseKind);

/// <summary>
/// Writes statement lines and, on request, breaks some of them in known ways. The truth set leaves by a separate field
/// and is never part of the CSV, so the reconciler cannot see the answers it is graded on.
/// </summary>
public static class StatementBuilder
{
    public const string Header = "line_ref,external_id,kind,provider_ref,gross_minor,fee_minor,net_minor,currency,occurred_at,batch_ref";
    private static readonly string[] Kinds = ["MISSING_PROVIDER", "AMOUNT_MISMATCH", "CURRENCY_MISMATCH", "FEE_MISMATCH", "DUPLICATE", "MISSING_INTERNAL"];

    public static (List<string> Lines, List<SeededError> Truth, HashSet<string> Unusable) Build(
        string batch, IReadOnlyList<SimOperation> rows, IReadOnlyDictionary<string, bool?> parentReportedOk, int errors, Random random)
    {
        var lines = new List<string>(rows.Count + errors);
        var truth = new List<SeededError>();
        // Operations whose own line cannot be matched. A refund of such a capture cannot be matched either.
        var unusable = new HashSet<string>();
        var plan = Enumerable.Range(0, rows.Count).OrderBy(_ => random.Next()).Take(Math.Min(errors, rows.Count))
            .Select((row, i) => (row, kind: Kinds[i % Kinds.Length])).ToDictionary(x => x.row, x => x.kind);

        void Add(SimOperation o, string reference, string external, long gross, long fee, long net, string currency) =>
            lines.Add($"{batch}-{lines.Count + 1:D6},{external},{o.Kind},{reference},{gross},{fee},{net},{currency},{o.ProcessedAt:yyyy-MM-ddTHH:mm:ss.ffffffZ},{batch}");

        for (var i = 0; i < rows.Count; i++)
        {
            var o = rows[i];
            var fault = plan.GetValueOrDefault(i);
            var delta = random.Next(1, 500);
            switch (fault)
            {
                case "MISSING_PROVIDER": break;
                case "AMOUNT_MISMATCH" when random.Next(2) == 0: Add(o, o.ProviderRef, o.ExternalId, o.AmountMinor + delta, 0, o.AmountMinor + delta, o.Currency); break;
                case "AMOUNT_MISMATCH": Add(o, o.ProviderRef, o.ExternalId, o.AmountMinor, 0, o.AmountMinor - delta, o.Currency); break;
                case "CURRENCY_MISMATCH": Add(o, o.ProviderRef, o.ExternalId, o.AmountMinor, 0, o.AmountMinor, "USD"); break;
                case "FEE_MISMATCH": Add(o, o.ProviderRef, o.ExternalId, o.AmountMinor, delta, o.AmountMinor - delta, o.Currency); break;
                default: Add(o, o.ProviderRef, o.ExternalId, o.AmountMinor, 0, o.AmountMinor, o.Currency); break;
            }
            if (fault == "DUPLICATE") Add(o, o.ProviderRef, o.ExternalId, o.AmountMinor, 0, o.AmountMinor, o.Currency);
            if (fault == "MISSING_INTERNAL")
            {
                var ghost = $"prv_ghost_{batch}_{i}";
                Add(o, ghost, $"unknown_{batch}_{i}", o.AmountMinor, 0, o.AmountMinor, o.Currency);
                truth.Add(new SeededError(ghost, fault));
            }
            else if (fault is not null) truth.Add(new SeededError(o.ProviderRef, fault));
            if (fault is "MISSING_PROVIDER" or "AMOUNT_MISMATCH" or "CURRENCY_MISMATCH" or "FEE_MISMATCH") unusable.Add(o.ProviderRef);
        }

        // Knock-on effect: the refund line is right, but the money it refunds was never confirmed.
        for (var i = 0; i < rows.Count; i++)
        {
            var o = rows[i];
            if (o.Kind != "REFUND" || unusable.Contains(o.ProviderRef) || o.ParentRef is null) continue;
            var parentBad = unusable.Contains(o.ParentRef) || parentReportedOk.GetValueOrDefault(o.ParentRef) == false;
            if (!parentBad) continue;
            truth.Add(new SeededError(o.ProviderRef, "UNRESOLVED_STATUS"));
            unusable.Add(o.ProviderRef);
        }
        return (lines, truth, unusable);
    }
}
