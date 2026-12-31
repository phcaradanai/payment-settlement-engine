namespace Pse.Reconciliation;

public static class CaseKind
{
    public const string MissingInternal = "MISSING_INTERNAL", MissingProvider = "MISSING_PROVIDER", Duplicate = "DUPLICATE", AmountMismatch = "AMOUNT_MISMATCH",
        CurrencyMismatch = "CURRENCY_MISMATCH", FeeMismatch = "FEE_MISMATCH", UnresolvedStatus = "UNRESOLVED_STATUS";
}

/// <summary>One stored statement line, with what the database knows about earlier lines like it.</summary>
public sealed class OpenLine
{
    public Guid Id { get; init; }
    public Guid ImportId { get; init; }
    public int LineNo { get; init; }
    public string LineRef { get; init; } = "";
    public string ExternalId { get; init; } = "";
    public string Kind { get; init; } = "";
    public string ProviderRef { get; init; } = "";
    public long GrossMinor { get; init; }
    public long FeeMinor { get; init; }
    public long NetMinor { get; init; }
    public string Currency { get; init; } = "";
    public string BatchRef { get; init; } = "";
    /// <summary>The same line, word for word, arrived in an earlier import from this source.</summary>
    public bool SeenBefore { get; init; }
}

/// <summary>What we recorded for one provider operation.</summary>
public sealed class InternalOperation
{
    public Guid AttemptId { get; init; }
    public Guid IntentId { get; init; }
    public Guid? RefundId { get; init; }
    public string ExternalId { get; init; } = "";
    public string Operation { get; init; } = "";
    public string Status { get; init; } = "";
    public string? ProviderRef { get; init; }
    public long AmountMinor { get; init; }
    public string Currency { get; init; } = "";
    /// <summary>Its money is booked as received, by a matched line or by a correction.</summary>
    public bool AlreadyReceived { get; init; }
    /// <summary>For a refund: the same for its capture.</summary>
    public bool CaptureReceived { get; init; }
}

public sealed record Decision(OpenLine Line, InternalOperation? Matched, string? CaseKind, InternalOperation? Related, object? Expected, object? Actual);

/// <summary>
/// Pure matching: lines and records in, decisions out. It has no way to post, resolve or change anything.
/// </summary>
public static class Matcher
{
    public static List<Decision> Match(IReadOnlyList<OpenLine> lines, IReadOnlyCollection<InternalOperation> operations)
    {
        var byRef = operations.Where(o => o.ProviderRef is not null).ToDictionary(o => (o.ProviderRef!, o.Operation));
        var byExternal = operations.ToDictionary(o => o.ExternalId);
        var received = operations.Where(o => o.AlreadyReceived).Select(o => o.AttemptId).ToHashSet();
        var settledCaptures = operations.Where(o => o.Operation == "REFUND" && o.CaptureReceived).Select(o => o.IntentId).ToHashSet();
        var listed = new HashSet<(Guid Import, string Ref, string Kind)>();
        var decisions = new List<Decision>(lines.Count);

        // Captures first: a refund can only be received against a capture whose money has arrived.
        foreach (var line in lines.OrderBy(l => l.Kind == "CAPTURE" ? 0 : 1).ThenBy(l => l.ImportId).ThenBy(l => l.LineNo))
        {
            var operation = byRef.GetValueOrDefault((line.ProviderRef, line.Kind));
            var firstInFile = listed.Add((line.ImportId, line.ProviderRef, line.Kind));

            if (line.SeenBefore || !firstInFile || (operation is not null && received.Contains(operation.AttemptId)))
            {
                decisions.Add(Case(line, CaseKind.Duplicate, operation, null, new { line.LineRef, line.ProviderRef, reason = line.SeenBefore ? "line reference already imported" : "operation already listed or received" }));
                continue;
            }
            if (operation is null)
            {
                var pending = byExternal.GetValueOrDefault(line.ExternalId);
                decisions.Add(pending is not null && pending.Operation == line.Kind && pending.Status is "PENDING" or "UNKNOWN"
                    ? Case(line, CaseKind.UnresolvedStatus, pending, new { status = pending!.Status }, new { status = "SUCCEEDED", line.ProviderRef })
                    : Case(line, CaseKind.MissingInternal, pending, null, new { line.ExternalId, line.GrossMinor, line.Currency }));
                continue;
            }
            if (operation.Status != "SUCCEEDED")
                decisions.Add(Case(line, CaseKind.UnresolvedStatus, operation, new { status = operation.Status }, new { status = "SUCCEEDED" }));
            else if (line.Currency != operation.Currency)
                decisions.Add(Case(line, CaseKind.CurrencyMismatch, operation, new { operation.Currency }, new { line.Currency }));
            else if (line.FeeMinor != 0)
                decisions.Add(Case(line, CaseKind.FeeMismatch, operation, new { fee_minor = 0 }, new { line.FeeMinor }));
            else if (line.GrossMinor != operation.AmountMinor || line.NetMinor != line.GrossMinor)
                decisions.Add(Case(line, CaseKind.AmountMismatch, operation, new { gross_minor = operation.AmountMinor, net_minor = operation.AmountMinor }, new { line.GrossMinor, line.NetMinor }));
            else if (line.Kind == "REFUND" && !settledCaptures.Contains(operation.IntentId))
                decisions.Add(Case(line, CaseKind.UnresolvedStatus, operation, new { capture = "matched to a statement" }, new { capture = "not matched yet" }));
            else
            {
                received.Add(operation.AttemptId);
                if (line.Kind == "CAPTURE") settledCaptures.Add(operation.IntentId);
                decisions.Add(new Decision(line, operation, null, operation, null, null));
            }
        }
        return decisions;
    }

    private static Decision Case(OpenLine line, string kind, InternalOperation? related, object? expected, object? actual) => new(line, null, kind, related, expected, actual);
}
