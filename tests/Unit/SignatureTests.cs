using System.Text;
using Pse.Shared;

namespace Pse.Tests.Unit;

public class SignatureTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
    private static readonly byte[] Body = Encoding.UTF8.GetBytes("""{"event_id":"e1"}""");

    private static SignatureResult Verify(string? header, byte[]? body = null, string[]? secrets = null, DateTimeOffset? now = null) =>
        Signatures.Verify(body ?? Body, header, secrets ?? ["current"], now ?? Now);

    [Fact] public void A_valid_signature_passes() => Assert.Equal(SignatureResult.Valid, Verify(Signatures.Sign(Body, "current", Now)));
    [Fact] public void The_previous_secret_works_during_rotation() => Assert.Equal(SignatureResult.Valid, Verify(Signatures.Sign(Body, "old", Now), secrets: ["current", "old"]));
    [Fact] public void Both_secrets_verify_what_was_signed_with_both()
    {
        var header = Signatures.Sign(Body, Now, "new", "old");
        foreach (var secret in new[] { "new", "old" }) Assert.Equal(SignatureResult.Valid, Verify(header, secrets: [secret]));
        Assert.Equal(SignatureResult.Mismatch, Verify(header, secrets: ["other"]));
    }

    /// <summary>The example of the Standard Webhooks specification.</summary>
    [Fact] public void The_standard_header_matches_the_published_example() => Assert.Equal("v1,g0hM9SsE+OTPJTGt/tmIKtSyZlE3uFJELVlNIOLJ1OE=",
        Signatures.SignStandard("msg_p5jXN8AQM9LWM0D4loKWxJek", "{\"test\": 2432232314}"u8, DateTimeOffset.FromUnixTimeSeconds(1614265330), "whsec_MfKQ9r8GKYqrTwjUPD8ILPZIo2LaLaSw"));

    [Fact] public void A_removed_secret_stops_working() => Assert.Equal(SignatureResult.Mismatch, Verify(Signatures.Sign(Body, "old", Now)));
    [Fact] public void An_empty_configured_secret_never_matches() => Assert.Equal(SignatureResult.Mismatch, Verify(Signatures.Sign(Body, "", Now), secrets: [""]));

    [Fact]
    public void One_changed_byte_fails()
    {
        var changed = Body.ToArray();
        changed[3] ^= 1;
        Assert.Equal(SignatureResult.Mismatch, Verify(Signatures.Sign(Body, "current", Now), changed));
    }

    [Theory]
    [InlineData(300, SignatureResult.Valid)]
    [InlineData(301, SignatureResult.Expired)]
    [InlineData(-301, SignatureResult.Expired)]
    public void The_replay_window_is_five_minutes(int secondsLater, SignatureResult expected) =>
        Assert.Equal(expected, Verify(Signatures.Sign(Body, "current", Now), now: Now.AddSeconds(secondsLater)));

    [Fact]
    public void The_timestamp_cannot_be_moved()
    {
        var header = Signatures.Sign(Body, "current", Now.AddHours(-1));
        var forged = $"t={Now.ToUnixTimeSeconds()},{header.Split(',')[1]}";
        Assert.Equal(SignatureResult.Mismatch, Verify(forged));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("t=abc,v1=00")]
    [InlineData("v1=0000000000000000000000000000000000000000000000000000000000000000")]
    [InlineData("t=1767323045")]
    [InlineData("t=1767323045,v1=zz")]
    public void Malformed_headers_are_refused(string? header) => Assert.Equal(SignatureResult.Malformed, Verify(header));

    [Fact]
    public void Merchant_secrets_differ_by_merchant_and_version()
    {
        var (a, b) = (Guid.NewGuid(), Guid.NewGuid());
        Assert.Equal(3, new HashSet<string> { Signatures.DeriveMerchantSecret("k", a, 1), Signatures.DeriveMerchantSecret("k", a, 2), Signatures.DeriveMerchantSecret("k", b, 1) }.Count);
    }
}
