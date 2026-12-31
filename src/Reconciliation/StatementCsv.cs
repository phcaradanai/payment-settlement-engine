using System.Globalization;
using System.Text;
using Pse.Shared;

namespace Pse.Reconciliation;

public sealed record StatementLine(int LineNo, string LineRef, string ExternalId, string Kind, string ProviderRef, long GrossMinor, long FeeMinor, long NetMinor, string Currency, DateTime OccurredAt, string BatchRef);

/// <summary>
/// Strict reader for the provider's CSV. One bad row rejects the whole file: half an import is worse than none.
/// Fields are plain tokens, so quoting is refused rather than half supported.
/// </summary>
public static class StatementCsv
{
    public const string Header = "line_ref,external_id,kind,provider_ref,gross_minor,fee_minor,net_minor,currency,occurred_at,batch_ref";
    public const int MaxBytes = 10 * 1024 * 1024;
    public const int MaxLines = 100_000;

    public static List<StatementLine> Parse(ReadOnlySpan<byte> utf8)
    {
        if (utf8.Length > MaxBytes) throw Bad(0, "the file is larger than 10 MB");
        string text;
        try { text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(utf8); }
        catch (DecoderFallbackException) { throw Bad(0, "the file is not valid UTF-8"); }

        var rows = text.TrimStart('\uFEFF').Split('\n').Select(r => r.TrimEnd('\r')).ToArray();
        if (rows[0] != Header) throw Bad(1, $"the header must be exactly: {Header}");
        var lines = new List<StatementLine>(rows.Length);
        for (var i = 1; i < rows.Length; i++)
        {
            if (rows[i].Length == 0 && i == rows.Length - 1) break;
            if (lines.Count == MaxLines) throw Bad(i + 1, $"more than {MaxLines} lines");
            var f = rows[i].Split(',');
            if (f.Length != 10) throw Bad(i + 1, "expected 10 fields");
            if (!Token(f[0]) || !Token(f[1]) || !Token(f[3]) || !Token(f[9])) throw Bad(i + 1, "references may only use letters, digits, '_', '-', '.' and ':' (up to 100)");
            if (f[2] is not ("CAPTURE" or "REFUND")) throw Bad(i + 1, "kind must be CAPTURE or REFUND");
            if (!Amount(f[4], out var gross) || gross <= 0 || !Amount(f[5], out var fee) || fee < 0 || !Amount(f[6], out var net)) throw Bad(i + 1, "amounts must be whole minor units");
            if (f[7].Length != 3 || !f[7].All(char.IsAsciiLetterUpper)) throw Bad(i + 1, "currency must be three capital letters");
            if (!DateTime.TryParse(f[8], CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var at)) throw Bad(i + 1, "occurred_at must be an ISO 8601 time");
            lines.Add(new StatementLine(i + 1, f[0], f[1], f[2], f[3], gross, fee, net, f[7], at, f[9]));
        }
        if (lines.Count == 0) throw Bad(0, "the statement has no lines");
        return lines;
    }

    public static string Write(IEnumerable<StatementLine> lines)
    {
        var sb = new StringBuilder(Header).Append('\n');
        foreach (var l in lines)
            sb.Append(CultureInfo.InvariantCulture, $"{l.LineRef},{l.ExternalId},{l.Kind},{l.ProviderRef},{l.GrossMinor},{l.FeeMinor},{l.NetMinor},{l.Currency},{l.OccurredAt.ToUniversalTime():yyyy-MM-ddTHH:mm:ss.ffffffZ},{l.BatchRef}\n");
        return sb.ToString();
    }

    private static bool Token(string s) => s.Length is > 0 and <= 100 && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.' or ':');
    private static bool Amount(string s, out long value) => long.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value) && value is >= -1_000_000_000_000 and <= 1_000_000_000_000;
    private static DomainException Bad(int line, string why) => DomainException.Invalid("invalid_statement", line == 0 ? $"Statement rejected: {why}." : $"Statement rejected at line {line}: {why}.");
}
