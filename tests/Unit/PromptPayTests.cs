using Pse.Payments;

namespace Pse.Tests.Unit;

public class PromptPayTests
{
    [Theory]
    [InlineData("081-234-5678", "0812345678")]
    [InlineData("+66 81 234 5678", "0812345678")]
    [InlineData("1-1017-00230-70-8", "1101700230708")]
    [InlineData("004999000288505", "004999000288505")]
    [InlineData("1-1017-00230-70-5", null)] // The last digit of a citizen ID checks the others.
    [InlineData("812345678", null)]
    [InlineData("081234567x", null)]
    [InlineData("๐๘๑๒๓๔๕๖๗๘", null)]
    [InlineData("", null)]
    public void An_id_is_read_as_people_write_it_and_a_wrong_one_is_refused(string typed, string? expected) => Assert.Equal(expected, PromptPay.Normalize(typed));

    /// <summary>CRC-16/CCITT-FALSE of "123456789" is 29B1 by definition. The rest follows the EMVCo tables.</summary>
    [Fact]
    public void A_code_holds_the_account_the_amount_and_a_checksum()
    {
        var code = PromptPay.Payload("0812345678", 12_050);
        Assert.StartsWith("00020101021229370016A000000677010111" + "01130066812345678", code, StringComparison.Ordinal);
        var fields = Read(code);
        Assert.Equal(("01", "12", "TH", "764", "120.50"), (fields["00"], fields["01"], fields["58"], fields["53"], fields["54"]));
        Assert.Equal(("A000000677010111", "0066812345678"), (Read(fields["29"])["00"], Read(fields["29"])["01"]));
        Assert.Equal(Crc(code[..^4]).ToString("X4", System.Globalization.CultureInfo.InvariantCulture), fields["63"]);
        Assert.Equal(0x29B1, Crc("123456789"));
        Assert.Equal("1101700230708", Read(Read(PromptPay.Payload("1101700230708", 1))["29"])["02"]);
        Assert.Equal("0.01", Read(PromptPay.Payload("004999000288505", 1))["54"]);
        var counter = Read(PromptPay.Payload("0812345678", null)); // The customer types the amount, and may scan it again and again.
        Assert.Equal(("11", false), (counter["01"], counter.ContainsKey("54")));
    }

    [Fact]
    public void Only_the_end_of_an_id_goes_to_the_audit_trail() => Assert.Equal(("…5678", null), (PromptPay.Masked("0812345678"), PromptPay.Masked(null)));

    private static Dictionary<string, string> Read(string text)
    {
        var fields = new Dictionary<string, string>();
        for (var at = 0; at < text.Length;)
        {
            var length = int.Parse(text.AsSpan(at + 2, 2), System.Globalization.CultureInfo.InvariantCulture);
            fields.Add(text.Substring(at, 2), text.Substring(at + 4, length));
            at += 4 + length;
        }
        return fields;
    }

    /// <summary>Written another way than in the product, with a table, so that both would have to be wrong in the same way.</summary>
    private static int Crc(string text)
    {
        var table = new int[256];
        for (var i = 0; i < 256; i++) { var c = i << 8; for (var b = 0; b < 8; b++) c = (c << 1) ^ ((c & 0x8000) == 0 ? 0 : 0x11021); table[i] = c & 0xFFFF; }
        return text.Aggregate(0xFFFF, (crc, ch) => ((crc << 8) & 0xFFFF) ^ table[(crc >> 8) ^ ch]);
    }
}
