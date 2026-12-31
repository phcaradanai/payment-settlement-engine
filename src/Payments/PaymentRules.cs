namespace Pse.Payments;

public static class IntentStatus
{
    public const string Created = "CREATED", AuthPending = "AUTH_PENDING", Authorized = "AUTHORIZED",
        CapturePending = "CAPTURE_PENDING", Captured = "CAPTURED", VoidPending = "VOID_PENDING", Voided = "VOIDED", Failed = "FAILED";
    public static readonly string[] All = [Created, AuthPending, Authorized, CapturePending, Captured, VoidPending, Voided, Failed];
}

public static class Operation
{
    public const string Authorize = "AUTHORIZE", Capture = "CAPTURE", Void = "VOID", Refund = "REFUND", Payout = "PAYOUT";
}

public enum IntentTrigger { AuthorizeRequested, AuthorizeApproved, AuthorizeDeclined, CaptureRequested, CaptureApproved, CaptureDeclined, VoidRequested, VoidApproved, VoidDeclined }

/// <summary>The whole lifecycle in one table. Anything not listed is illegal. See ADR 0002.</summary>
public static class IntentStateMachine
{
    private static readonly Dictionary<(string, IntentTrigger), string> Table = new()
    {
        [(IntentStatus.Created, IntentTrigger.AuthorizeRequested)] = IntentStatus.AuthPending,
        [(IntentStatus.Created, IntentTrigger.VoidRequested)] = IntentStatus.Voided,
        [(IntentStatus.AuthPending, IntentTrigger.AuthorizeApproved)] = IntentStatus.Authorized,
        [(IntentStatus.AuthPending, IntentTrigger.AuthorizeDeclined)] = IntentStatus.Failed,
        [(IntentStatus.Authorized, IntentTrigger.CaptureRequested)] = IntentStatus.CapturePending,
        [(IntentStatus.Authorized, IntentTrigger.VoidRequested)] = IntentStatus.VoidPending,
        [(IntentStatus.CapturePending, IntentTrigger.CaptureApproved)] = IntentStatus.Captured,
        [(IntentStatus.CapturePending, IntentTrigger.CaptureDeclined)] = IntentStatus.Authorized,
        [(IntentStatus.VoidPending, IntentTrigger.VoidApproved)] = IntentStatus.Voided,
        [(IntentStatus.VoidPending, IntentTrigger.VoidDeclined)] = IntentStatus.Authorized,
    };

    public static string? Next(string status, IntentTrigger trigger) => Table.GetValueOrDefault((status, trigger));
}

public static class Fees
{
    /// <summary>floor(amount * bps / 10000). The merchant keeps the remainder.</summary>
    public static long Calculate(long amountMinor, int feeBps)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(amountMinor);
        ArgumentOutOfRangeException.ThrowIfNegative(feeBps);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(feeBps, 5000);
        return (long)((Int128)amountMinor * feeBps / 10_000);
    }

    /// <summary>
    /// How much fee this refund gives back. Works on the running total, so any split of a full refund returns exactly the fee.
    /// </summary>
    public static long Reversal(long feeMinor, long capturedMinor, long refundedIncludingThis, long alreadyReversed)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capturedMinor);
        if (refundedIncludingThis < 0 || refundedIncludingThis > capturedMinor)
            throw new ArgumentOutOfRangeException(nameof(refundedIncludingThis), "Refunds cannot exceed the captured amount.");
        return checked((long)((Int128)feeMinor * refundedIncludingThis / capturedMinor) - alreadyReversed);
    }

    /// <summary>
    /// What a refund costs the merchant, on top of the refunds before it that still wait for an answer. It never costs more than this, also if some of those are declined.
    /// </summary>
    public static long ShareOfRefund(Intent intent, long amountMinor)
    {
        var before = checked(intent.RefundedMinor + intent.RefundPendingMinor);
        return amountMinor - Reversal(intent.FeeMinor, intent.CapturedMinor, checked(before + amountMinor), Reversal(intent.FeeMinor, intent.CapturedMinor, before, 0));
    }
}
