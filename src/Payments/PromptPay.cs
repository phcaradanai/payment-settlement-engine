using System.Globalization;
using System.Text;
using Pse.Shared;

namespace Pse.Payments;

/// <summary>
/// The text inside a PromptPay QR code (EMVCo merchant-presented mode, with the credit transfer template of Thailand). Any Thai banking app
/// can pay it. The money goes from the customer's bank straight to the shop's: neither we nor a provider touch it, and nobody tells us that it arrived.
/// </summary>
public static class PromptPay
{
    /// <summary>What a person types, without spaces and dashes: a mobile number, a citizen or tax ID, or an e-wallet ID. Null if it is none of these.</summary>
    public static string? Normalize(string? typed)
    {
        var id = new string([.. (typed ?? "").Where(c => c is not (' ' or '-'))]);
        if (id.StartsWith("+66", StringComparison.Ordinal)) id = "0" + id[3..];
        if (!id.All(char.IsAsciiDigit)) return null;
        // A citizen ID ends with a check digit, so a typing mistake is found here and not by a customer who pays a stranger.
        return id.Length switch { 10 when id[0] == '0' => id, 13 when IsCitizenId(id) => id, 15 => id, _ => null };
    }

    private static bool IsCitizenId(string id)
    {
        var sum = 0;
        for (var i = 0; i < 12; i++) sum += (id[i] - '0') * (13 - i);
        return (11 - sum % 11) % 10 == id[12] - '0';
    }

    /// <param name="amountMinor">Null for a code to put on the counter: whoever scans it types the amount.</param>
    public static string Payload(string id, long? amountMinor)
    {
        var target = id.Length switch { 10 => Field("01", $"0066{id[1..]}"), 13 => Field("02", id), 15 => Field("03", id), _ => throw new ArgumentException("not a PromptPay ID", nameof(id)) };
        var text = Field("00", "01") + Field("01", amountMinor is null ? "11" : "12") + Field("29", Field("00", "A000000677010111") + target) + Field("58", "TH") + Field("53", "764")
            + (amountMinor is { } a ? Field("54", string.Create(CultureInfo.InvariantCulture, $"{a / 100}.{a % 100:00}")) : "") + "6304";
        return text + Checksum(text).ToString("X4", CultureInfo.InvariantCulture);
    }

    /// <summary>For the audit trail and the screens of people who do not need all of it.</summary>
    public static string? Masked(string? id) => id is null ? null : $"…{id[^4..]}";

    private static string Field(string tag, string value) => string.Create(CultureInfo.InvariantCulture, $"{tag}{value.Length:00}{value}");

    /// <summary>CRC-16/CCITT-FALSE over everything before it, its own tag and length included.</summary>
    private static int Checksum(string text)
    {
        var crc = 0xFFFF;
        foreach (var b in Encoding.ASCII.GetBytes(text))
        {
            crc ^= b << 8;
            for (var i = 0; i < 8; i++) crc = ((crc & 0x8000) != 0 ? (crc << 1) ^ 0x1021 : crc << 1) & 0xFFFF;
        }
        return crc;
    }
}
