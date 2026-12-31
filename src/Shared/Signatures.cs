using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Pse.Shared;

public enum SignatureResult { Valid, Malformed, Expired, Mismatch }

/// <summary>
/// HMAC-SHA256 over "{timestamp}.{raw body}", sent as "t=...,v1=...".
/// The timestamp is signed, so it cannot be moved to widen the replay window.
/// </summary>
public static class Signatures
{
    public const string Header = "Pse-Signature";
    public static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(5);

    public static string Sign(ReadOnlySpan<byte> body, string secret, DateTimeOffset now) => Sign(body, now, secret);

    /// <param name="secrets">One, or two while a secret is being replaced. The receiver accepts either.</param>
    public static string Sign(ReadOnlySpan<byte> body, DateTimeOffset now, params ReadOnlySpan<string> secrets)
    {
        var t = now.ToUnixTimeSeconds();
        var header = $"t={t}";
        foreach (var secret in secrets) header += $",v1={Convert.ToHexStringLower(Mac(body, secret, t))}";
        return header;
    }

    /// <summary>
    /// The webhook-signature header of the Standard Webhooks specification, so that merchants can verify with a library instead of code of their own.
    /// The key is what follows "whsec_", read as base64.
    /// </summary>
    public static string SignStandard(string messageId, ReadOnlySpan<byte> body, DateTimeOffset now, params ReadOnlySpan<string> secrets)
    {
        var header = "";
        foreach (var secret in secrets)
        {
            using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, Convert.FromBase64String(secret["whsec_".Length..]));
            hmac.AppendData(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{messageId}.{now.ToUnixTimeSeconds()}.")));
            hmac.AppendData(body);
            header += $"{(header.Length > 0 ? " " : "")}v1,{Convert.ToBase64String(hmac.GetHashAndReset())}";
        }
        return header;
    }

    /// <param name="secrets">Current secret first, then the previous one while a rotation is in progress.</param>
    public static SignatureResult Verify(ReadOnlySpan<byte> body, string? header, IEnumerable<string> secrets, DateTimeOffset now)
    {
        long timestamp = 0;
        var candidates = new List<byte[]>();
        foreach (var part in (header ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var (key, value) = part.Split('=', 2) is [var k, var v] ? (k, v) : ("", "");
            if (key == "t" && !long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out timestamp)) return SignatureResult.Malformed;
            if (key == "v1")
            {
                if (value.Length != 64 || !value.All(char.IsAsciiHexDigit)) return SignatureResult.Malformed;
                candidates.Add(Convert.FromHexString(value));
            }
        }
        if (timestamp <= 0 || candidates.Count is 0 or > 4) return SignatureResult.Malformed;

        var matched = false;
        foreach (var secret in secrets.Where(s => s.Length > 0))
        {
            var expected = Mac(body, secret, timestamp);
            // No early exit: every comparison runs in constant time.
            foreach (var candidate in candidates) matched |= CryptographicOperations.FixedTimeEquals(expected, candidate);
        }
        if (!matched) return SignatureResult.Mismatch;
        return Math.Abs(now.ToUnixTimeSeconds() - timestamp) <= Tolerance.TotalSeconds ? SignatureResult.Valid : SignatureResult.Expired;
    }

    private static byte[] Mac(ReadOnlySpan<byte> body, string secret, long timestamp)
    {
        using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(secret));
        hmac.AppendData(Encoding.ASCII.GetBytes(timestamp.ToString(CultureInfo.InvariantCulture) + "."));
        hmac.AppendData(body);
        return hmac.GetHashAndReset();
    }

    /// <summary>
    /// A merchant's callback secret is derived from the master key, so no usable secret is stored in the database.
    /// Raising the version rotates it.
    /// </summary>
    public static string DeriveMerchantSecret(string masterKey, Guid merchantId, int version) =>
        "whsec_" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(masterKey), Encoding.UTF8.GetBytes($"merchant-webhook:{merchantId}:{version}")));
}
