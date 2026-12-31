using System.Text;
using Pse.Reconciliation;
using Pse.Shared;

namespace Pse.Tests.Unit;

public class StatementCsvTests
{
    private const string Header = StatementCsv.Header;

    [Theory]
    [InlineData("", "header")]
    [InlineData("wrong,header\n", "header")]
    [InlineData(Header + "\n", "no lines")]
    [InlineData(Header + "\nl1,e1,CAPTURE,p1,1.5,0,1.5,THB,2026-01-01T00:00:00Z,b1\n", "whole minor units")]
    [InlineData(Header + "\nl1,e1,CAPTURE,p1,99999999999999999999,0,1,THB,2026-01-01T00:00:00Z,b1\n", "whole minor units")]
    [InlineData(Header + "\nl1,e1,CAPTURE,p1,-1,0,-1,THB,2026-01-01T00:00:00Z,b1\n", "whole minor units")]
    [InlineData(Header + "\nl1,e1,PAYOUT,p1,1,0,1,THB,2026-01-01T00:00:00Z,b1\n", "kind")]
    [InlineData(Header + "\nl1,=cmd(),CAPTURE,p1,1,0,1,THB,2026-01-01T00:00:00Z,b1\n", "references")]
    [InlineData(Header + "\nl1,\"e1\",CAPTURE,p1,1,0,1,THB,2026-01-01T00:00:00Z,b1\n", "references")]
    [InlineData(Header + "\nl1,e1,CAPTURE,p1,1,0,1,thb,2026-01-01T00:00:00Z,b1\n", "currency")]
    [InlineData(Header + "\nl1,e1,CAPTURE,p1,1,0,1,THB,yesterday,b1\n", "occurred_at")]
    [InlineData(Header + "\nl1,e1,CAPTURE,p1,1,0,1,THB,2026-01-01T00:00:00Z\n", "10 fields")]
    [InlineData(Header + "\nl1,e1,CAPTURE,p1,1,0,1,THB,2026-01-01T00:00:00Z,b1\n\nl2,e2,CAPTURE,p2,1,0,1,THB,2026-01-01T00:00:00Z,b1\n", "line 3")]
    public void Malformed_files_are_rejected_with_the_reason(string csv, string mentions)
    {
        var e = Assert.Throws<DomainException>(() => StatementCsv.Parse(Encoding.UTF8.GetBytes(csv)));
        Assert.Contains(mentions, e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Invalid_utf8_is_rejected() => Assert.Throws<DomainException>(() => StatementCsv.Parse([0xC3, 0x28]));

    [Fact]
    public void Write_then_parse_gives_the_same_lines()
    {
        StatementLine[] lines = [new(2, "l1", "e1", "CAPTURE", "p1", 10, 0, 10, "THB", new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc).AddTicks(1234560), "b1"), new(3, "l2", "e2", "REFUND", "p2", 5, 1, 4, "USD", DateTime.UnixEpoch, "b1")];
        Assert.Equal(lines, StatementCsv.Parse(Encoding.UTF8.GetBytes(StatementCsv.Write(lines))));
    }
}

public class MatcherTests
{
    private static readonly Guid Import = Guid.NewGuid(), Intent = Guid.NewGuid();
    private static OpenLine Line(int no = 1, string kind = "CAPTURE", string reference = "p1", long gross = 100, long fee = 0, long? net = null, string currency = "THB", bool seen = false) =>
        new() { Id = Guid.NewGuid(), ImportId = Import, LineNo = no, LineRef = $"l{no}", ExternalId = "e-" + reference, Kind = kind, ProviderRef = reference, GrossMinor = gross, FeeMinor = fee, NetMinor = net ?? gross - fee, Currency = currency, BatchRef = "b", SeenBefore = seen };
    private static InternalOperation Op(string kind = "CAPTURE", string? reference = "p1", string status = "SUCCEEDED", bool matched = false, bool settled = false) =>
        new() { AttemptId = Guid.NewGuid(), IntentId = Intent, ExternalId = "e-" + (reference ?? "p1"), Operation = kind, Status = status, ProviderRef = reference, AmountMinor = 100, Currency = "THB", AlreadyReceived = matched, CaptureReceived = settled };
    private static string? One(OpenLine line, params InternalOperation[] operations) => Matcher.Match([line], operations).Single().CaseKind;

    [Fact] public void Exact_line_matches() => Assert.Null(One(Line(), Op()));
    [Fact] public void Unknown_reference_is_missing_internally() => Assert.Equal(CaseKind.MissingInternal, One(Line()));
    [Fact] public void Reference_of_another_kind_does_not_match() => Assert.Equal(CaseKind.MissingInternal, One(Line(kind: "REFUND"), Op()));
    [Fact] public void Wrong_amount() => Assert.Equal(CaseKind.AmountMismatch, One(Line(gross: 101), Op()));
    [Fact] public void Net_that_does_not_add_up() => Assert.Equal(CaseKind.AmountMismatch, One(Line(net: 99), Op()));
    [Fact] public void Wrong_currency_wins_over_wrong_amount() => Assert.Equal(CaseKind.CurrencyMismatch, One(Line(gross: 101, currency: "USD"), Op()));
    [Fact] public void Any_provider_fee_is_reported() => Assert.Equal(CaseKind.FeeMismatch, One(Line(fee: 3), Op()));
    [Fact] public void Already_matched_operation() => Assert.Equal(CaseKind.Duplicate, One(Line(), Op(matched: true)));
    [Fact] public void Line_reference_from_an_earlier_file() => Assert.Equal(CaseKind.Duplicate, One(Line(seen: true), Op()));
    [Fact] public void Our_side_is_still_unknown() => Assert.Equal(CaseKind.UnresolvedStatus, One(Line(), Op(reference: null, status: "UNKNOWN")));
    [Fact] public void We_recorded_a_decline() => Assert.Equal(CaseKind.UnresolvedStatus, One(Line(), Op(status: "DECLINED")));
    [Fact] public void Refund_before_its_capture_was_received() => Assert.Equal(CaseKind.UnresolvedStatus, One(Line(kind: "REFUND"), Op("REFUND")));
    [Fact] public void Refund_after_its_capture_was_received() => Assert.Null(One(Line(kind: "REFUND"), Op("REFUND", settled: true)));

    [Fact]
    public void Second_copy_in_one_file_is_the_duplicate() =>
        Assert.Equal([null, CaseKind.Duplicate], Matcher.Match([Line(1), Line(2)], [Op()]).Select(d => d.CaseKind));

    [Fact]
    public void A_refund_listed_above_its_capture_still_matches() =>
        Assert.All(Matcher.Match([Line(1, "REFUND", "p2"), Line(2)], [Op(), Op("REFUND", "p2")]), d => Assert.Null(d.CaseKind));
}
