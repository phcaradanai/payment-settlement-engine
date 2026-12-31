using Pse.Ledger;

namespace Pse.Tests.Unit;

public class LedgerRulesTests
{
    private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid(), C = Guid.NewGuid();

    [Fact]
    public void Balanced_postings_pass_and_zero_lines_are_dropped() =>
        Assert.Equal(2, LedgerService.Validate([Posting.Debit(A, 5), Posting.Credit(B, 5), Posting.Credit(C, 0)]).Count);

    [Fact]
    public void Unbalanced_postings_are_refused() => Assert.Throws<ArgumentException>(() => LedgerService.Validate([Posting.Debit(A, 5), Posting.Credit(B, 4)]));

    [Fact]
    public void One_line_is_not_a_journal() => Assert.Throws<ArgumentException>(() => LedgerService.Validate([Posting.Debit(A, 5)]));

    [Fact]
    public void Negative_amounts_are_refused() => Assert.Throws<ArgumentException>(() => LedgerService.Validate([Posting.Debit(A, -5), Posting.Credit(B, -5)]));

    [Fact]
    public void Overflow_throws_instead_of_wrapping() =>
        Assert.Throws<OverflowException>(() => LedgerService.Validate([Posting.Debit(A, long.MaxValue), Posting.Debit(A, 1), Posting.Credit(B, long.MaxValue), Posting.Credit(B, 1)]));
}
