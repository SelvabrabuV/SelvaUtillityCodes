using System.Net;
using TreeckoRemote.Core.Security;

namespace TreeckoRemote.Tests.Core;

public class LocalNetworkTests
{
    [Theory]
    [InlineData("192.168.1.20", true)]
    [InlineData("10.0.0.5", true)]
    [InlineData("172.16.0.1", true)]
    [InlineData("172.31.255.255", true)]
    [InlineData("169.254.10.10", true)]
    [InlineData("100.101.102.103", true)]      // Tailscale / carrier-grade NAT
    [InlineData("127.0.0.1", true)]
    [InlineData("::1", true)]
    [InlineData("fe80::1", true)]
    [InlineData("fd12:3456::1", true)]
    [InlineData("::ffff:192.168.0.9", true)]   // IPv4-mapped, as Kestrel reports on dual-mode sockets
    [InlineData("172.32.0.1", false)]
    [InlineData("172.15.0.1", false)]
    [InlineData("100.128.0.1", false)]
    [InlineData("8.8.8.8", false)]
    [InlineData("::ffff:8.8.8.8", false)]
    [InlineData("2001:4860:4860::8888", false)]
    public void Only_local_network_addresses_count_as_private(string address, bool expected) =>
        Assert.Equal(expected, LocalNetwork.IsPrivateAddress(IPAddress.Parse(address)));

    [Fact]
    public void Requests_are_served_only_when_enabled_and_from_the_local_network()
    {
        var home = IPAddress.Parse("192.168.1.30");
        Assert.True(LocalNetwork.Allows(true, home));
        Assert.False(LocalNetwork.Allows(false, home));
        Assert.False(LocalNetwork.Allows(true, IPAddress.Parse("203.0.113.9")));
        Assert.False(LocalNetwork.Allows(true, null));
    }

    [Fact]
    public void Security_code_is_the_first_64_bits_of_the_fingerprint()
    {
        var fp = LocalNetwork.Fingerprint([1, 2, 3]);
        Assert.Matches("^[0-9a-f]{64}$", fp);
        var code = LocalNetwork.SecurityCode(fp);
        Assert.Matches("^[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{4}$", code);
        Assert.Equal(fp[..16].ToUpperInvariant(), code.Replace("-", ""));
    }

    [Fact]
    public void Connect_uri_carries_the_address_fingerprint_and_name()
    {
        var fp = new string('a', 64);
        var uri = new Uri(LocalNetwork.ConnectUri("https://192.168.1.5:47801", fp, "Selva's PC"));
        Assert.Equal("treecko", uri.Scheme);
        Assert.Equal("connect", uri.Host);
        var q = System.Web.HttpUtility.ParseQueryString(uri.Query);
        Assert.Equal("https://192.168.1.5:47801", q["url"]);
        Assert.Equal(fp, q["fp"]);
        Assert.Equal("Selva's PC", q["name"]);
    }
}
