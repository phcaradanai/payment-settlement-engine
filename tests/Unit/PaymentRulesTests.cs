using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using Pse.Payments;

namespace Pse.Tests.Unit;

public class PaymentRulesTests
{
    [Theory]
    [InlineData(10_000, 300, 300)]
    [InlineData(9_999, 300, 299)]   // 299.97 rounds down
    [InlineData(1, 300, 0)]
    [InlineData(33, 300, 0)]        // 0.99
    [InlineData(34, 300, 1)]        // 1.02
    [InlineData(10_000, 0, 0)]
    [InlineData(long.MaxValue, 5000, long.MaxValue / 2)] // no overflow on the way
    public void Fee_is_floored(long amount, int bps, long expected) => Assert.Equal(expected, Fees.Calculate(amount, bps));

    [Fact]
    public void Documented_three_way_refund_matches_the_accounting_model()
    {
        long reversed = 0;
        var parts = new List<long>();
        foreach (var cumulative in new long[] { 3333, 6666, 9999 })
        {
            var part = Fees.Reversal(299, 9999, cumulative, reversed);
            reversed += part;
            parts.Add(part);
        }
        Assert.Equal([99, 100, 100], parts);
    }

    /// <summary>Any amount, any fee, any way of splitting the refund: each part is legal and the total is exact.</summary>
    [Property(MaxTest = 2000)]
    public Property Any_split_of_a_full_refund_returns_exactly_the_fee() =>
        Prop.ForAll(
            (from captured in Gen.Choose(1, 5_000_000) from bps in Gen.Choose(0, 5000) from cuts in Gen.Choose(0, captured).ListOf() select (captured, bps, cuts)).ToArbitrary(),
            input =>
            {
                var (captured, bps, cuts) = input;
                var fee = Fees.Calculate(captured, bps);
                long reversed = 0, refunded = 0;
                foreach (var cumulative in cuts.Append(captured).Order().Distinct().Where(x => x > 0))
                {
                    var amount = cumulative - refunded;
                    var part = Fees.Reversal(fee, captured, cumulative, reversed);
                    if (part < 0 || part > amount) return false; // the merchant's share of a refund is never negative
                    (reversed, refunded) = (reversed + part, cumulative);
                    if (captured - refunded - (fee - reversed) < 0) return false; // nor is what remains payable
                }
                return reversed == fee;
            });

    [Fact]
    public void Refund_beyond_the_capture_is_refused() => Assert.Throws<ArgumentOutOfRangeException>(() => Fees.Reversal(300, 10_000, 10_001, 0));

    [Fact]
    public void Only_the_documented_transitions_exist()
    {
        var actual = (from s in IntentStatus.All from t in Enum.GetValues<IntentTrigger>() let n = IntentStateMachine.Next(s, t) where n is not null select $"{s} {t} {n}").Order(StringComparer.Ordinal);
        string[] documented =
        [
            "CREATED AuthorizeRequested AUTH_PENDING", "CREATED VoidRequested VOIDED",
            "AUTH_PENDING AuthorizeApproved AUTHORIZED", "AUTH_PENDING AuthorizeDeclined FAILED",
            "AUTHORIZED CaptureRequested CAPTURE_PENDING", "AUTHORIZED VoidRequested VOID_PENDING",
            "CAPTURE_PENDING CaptureApproved CAPTURED", "CAPTURE_PENDING CaptureDeclined AUTHORIZED",
            "VOID_PENDING VoidApproved VOIDED", "VOID_PENDING VoidDeclined AUTHORIZED",
        ];
        Assert.Equal(documented.Order(StringComparer.Ordinal), actual);
    }

    [Theory]
    [InlineData(IntentStatus.Captured)]
    [InlineData(IntentStatus.Voided)]
    [InlineData(IntentStatus.Failed)]
    public void Terminal_states_have_no_way_out(string status) =>
        Assert.All(Enum.GetValues<IntentTrigger>(), t => Assert.Null(IntentStateMachine.Next(status, t)));
}
