using System.Net;
using Pse.Payments;
using Pse.Shared;

namespace Pse.Tests.Unit;

public class PublicInternetTests
{
    [Theory]
    [InlineData("8.8.8.8")] [InlineData("1.1.1.1")] [InlineData("172.15.255.255")] [InlineData("172.32.0.1")] [InlineData("100.63.255.255")] [InlineData("223.255.255.255")]
    [InlineData("2606:4700:4700::1111")] [InlineData("2a00:1450:4001::1")] [InlineData("::ffff:8.8.8.8")]
    public void Addresses_of_the_public_internet_may_be_reached(string address) => Assert.True(PublicInternet.Contains(IPAddress.Parse(address)));

    [Theory]
    [InlineData("0.0.0.0")] [InlineData("10.1.2.3")] [InlineData("100.64.0.1")] [InlineData("127.0.0.1")] [InlineData("127.255.0.9")] [InlineData("169.254.169.254")] [InlineData("172.16.0.1")] [InlineData("172.31.255.255")]
    [InlineData("192.0.0.8")] [InlineData("192.0.2.1")] [InlineData("192.168.1.1")] [InlineData("198.19.0.1")] [InlineData("198.51.100.7")] [InlineData("203.0.113.9")] [InlineData("224.0.0.1")] [InlineData("255.255.255.255")]
    [InlineData("::")] [InlineData("::1")] [InlineData("fe80::1")] [InlineData("fc00::1")] [InlineData("fd00:ec2::254")] [InlineData("ff02::1")] [InlineData("64:ff9b::a00:1")] [InlineData("2001:db8::1")] [InlineData("2001::1")]
    [InlineData("2002:7f00:1::")] [InlineData("3fff::1")] [InlineData("::ffff:10.0.0.1")] [InlineData("::ffff:169.254.169.254")] [InlineData("::127.0.0.1")]
    public void Our_own_network_may_not(string address) => Assert.False(PublicInternet.Contains(IPAddress.Parse(address)));

    [Theory]
    [InlineData("https://shop.co.th/hooks", true)] [InlineData("https://shop.co.th:443/hooks?a=1", true)] [InlineData("https://ร้าน.ไทย/hooks", true)]
    [InlineData("http://shop.co.th/hooks", false)] [InlineData("https://shop.co.th:8443/", false)] [InlineData("https://user:pw@shop.co.th/", false)] [InlineData("ftp://shop.co.th/", false)]
    [InlineData("https://8.8.8.8/", false)] [InlineData("https://[2606:4700:4700::1111]/", false)] [InlineData("https://2130706433/", false)] [InlineData("https://0x7f.1/", false)] [InlineData("https://127.1/", false)]
    [InlineData("https://localhost/", false)] [InlineData("https://db/", false)] [InlineData("https://db./", false)] [InlineData("https://metadata.google.internal/", false)] [InlineData("https://metadata.google.internal./", false)]
    [InlineData("https://printer.local/", false)] [InlineData("https://api.localhost/", false)] [InlineData("nonsense", false)] [InlineData("", false)]
    public void Only_a_plain_https_address_with_a_public_name_can_be_registered(string url, bool allowed)
    {
        Assert.Equal(allowed, new NotificationOptions { AllowPublicHosts = true }.IsAllowed(url));
        Assert.False(new NotificationOptions().IsAllowed(url));
    }
}
