using System.Text.Json.Serialization;

namespace Pse.Payments;

public sealed class Intent
{
    public Guid Id { get; init; }
    public Guid MerchantId { get; init; }
    public string Reference { get; init; } = "";
    public long AmountMinor { get; init; }
    public string Currency { get; init; } = "";
    public string Status { get; init; } = "";
    public int FeeBps { get; init; }
    public long AuthorizedMinor { get; init; }
    public long CapturedMinor { get; init; }
    public long FeeMinor { get; init; }
    public long RefundedMinor { get; init; }
    public long RefundPendingMinor { get; init; }
    public long FeeReversedMinor { get; init; }
    [JsonIgnore] public string? ProviderAuthRef { get; init; }
    public string? SandboxScenario { get; init; }
    public string? LastError { get; init; }
    public int Version { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime UpdatedAt { get; init; }
    public DateTime? CapturedAt { get; init; }
    public DateTime? ProviderSettledAt { get; init; }

    public string RefundStatus => RefundedMinor == 0 ? "NONE" : RefundedMinor == CapturedMinor ? "REFUNDED" : "PARTIALLY_REFUNDED";
    /// <summary>What the merchant is owed for this payment, after refunds and fees.</summary>
    public long MerchantNetMinor => CapturedMinor - RefundedMinor - (FeeMinor - FeeReversedMinor);
}

public sealed class Refund
{
    public Guid Id { get; init; }
    public Guid IntentId { get; init; }
    public Guid MerchantId { get; init; }
    public long AmountMinor { get; init; }
    public long FeeReversalMinor { get; init; }
    public string Status { get; init; } = "";
    public string? Reason { get; init; }
    public string? ProviderRef { get; init; }
    /// <summary>The money had already been paid out, so the merchant's share is taken back from a later payout.</summary>
    public bool AfterPayout { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime? CompletedAt { get; init; }
    public DateTime? ProviderSettledAt { get; init; }
}

public sealed class Attempt
{
    public Guid Id { get; init; }
    public string Operation { get; init; } = "";
    public string ExternalId { get; init; } = "";
    public Guid MerchantId { get; init; }
    public Guid? IntentId { get; init; }
    public Guid? RefundId { get; init; }
    public Guid? BatchId { get; init; }
    public long AmountMinor { get; init; }
    public string Currency { get; init; } = "";
    public string? ParentRef { get; init; }
    public string? Scenario { get; init; }
    public string Status { get; init; } = "";
    public string? ProviderRef { get; init; }
    public DateTime? ProviderProcessedAt { get; init; }
    public string? DeclineReason { get; init; }
    [JsonIgnore] public string? IdemOperation { get; init; }
    [JsonIgnore] public string? IdemKey { get; init; }
    public int Checks { get; init; }
    public DateTime NextCheckAt { get; init; }
    public DateTime? LastCheckedAt { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime? CompletedAt { get; init; }

    [JsonIgnore] public bool IsFinal => Status is "SUCCEEDED" or "DECLINED";
}

/// <summary>A response ready to send: what the first caller got is byte for byte what a retry gets.</summary>
public sealed record StoredResponse(int StatusCode, string Body, bool Replayed);
