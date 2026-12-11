using System.Net;
using Breakpoint.Engine.Safety;

namespace Breakpoint.Engine.Tests.Safety;

public sealed class AddressGuardTests
{
    [Theory]
    // IPv4 special-purpose ranges, including both edges where it matters.
    [InlineData("0.0.0.0")]
    [InlineData("0.255.255.255")]
    [InlineData("10.0.0.1")]
    [InlineData("10.255.255.255")]
    [InlineData("100.64.0.0")]
    [InlineData("100.127.255.255")]
    [InlineData("127.0.0.1")]
    [InlineData("127.255.255.254")]
    [InlineData("169.254.169.254")] // Azure IMDS
    [InlineData("169.254.0.1")]
    [InlineData("168.63.129.16")]   // Azure WireServer
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.255")]
    [InlineData("192.0.0.8")]
    [InlineData("192.0.2.1")]
    [InlineData("192.88.99.1")]
    [InlineData("192.168.0.1")]
    [InlineData("192.168.255.255")]
    [InlineData("198.18.0.1")]
    [InlineData("198.19.255.255")]
    [InlineData("198.51.100.7")]
    [InlineData("203.0.113.9")]
    [InlineData("224.0.0.1")]
    [InlineData("239.255.255.250")]
    [InlineData("240.0.0.1")]
    [InlineData("255.255.255.255")]
    // IPv6: loopback, unspecified, ULA, link-local, site-local, multicast, discard.
    [InlineData("::")]
    [InlineData("::1")]
    [InlineData("fc00::1")]
    [InlineData("fd12:3456:789a::1")]
    [InlineData("fe80::1")]
    [InlineData("fec0::1")]
    [InlineData("ff02::1")]
    [InlineData("100::1")]
    // IPv6 forms that carry an IPv4 address.
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("::ffff:169.254.169.254")]
    [InlineData("::ffff:10.0.0.1")]
    [InlineData("::127.0.0.1")]            // IPv4-compatible (deprecated)
    [InlineData("64:ff9b::a00:1")]         // NAT64 of 10.0.0.1
    [InlineData("2002:c0a8:101::1")]       // 6to4 of 192.168.1.1
    [InlineData("2001:0:4136:e378::1")]    // Teredo
    // IPv6 documentation.
    [InlineData("2001:db8::1")]
    [InlineData("3fff::1")]
    public void Non_public_addresses_are_blocked(string address) =>
        Assert.False(AddressGuard.PublicOnly.IsAllowed(IPAddress.Parse(address)));

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("1.1.1.1")]
    [InlineData("20.91.1.1")]             // Azure public range (Sweden Central)
    [InlineData("9.255.255.255")]         // just below 10/8
    [InlineData("11.0.0.0")]              // just above 10/8
    [InlineData("100.63.255.255")]        // just below CGNAT
    [InlineData("100.128.0.0")]           // just above CGNAT
    [InlineData("169.253.255.255")]
    [InlineData("168.63.129.17")]
    [InlineData("172.15.255.255")]
    [InlineData("172.32.0.0")]
    [InlineData("192.167.255.255")]
    [InlineData("223.255.255.255")]       // just below multicast
    [InlineData("::ffff:8.8.8.8")]
    [InlineData("2001:4860:4860::8888")]
    [InlineData("2606:4700:4700::1111")]
    [InlineData("2a01:111:f400::1")]
    public void Public_addresses_are_allowed(string address) =>
        Assert.True(AddressGuard.PublicOnly.IsAllowed(IPAddress.Parse(address)));

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("127.10.0.1")]
    [InlineData("::1")]
    [InlineData("::ffff:127.0.0.1")]
    public void Loopback_is_allowed_only_by_the_development_guard(string address)
    {
        Assert.True(AddressGuard.PublicOrLoopback.IsAllowed(IPAddress.Parse(address)));
        Assert.False(AddressGuard.PublicOnly.IsAllowed(IPAddress.Parse(address)));
    }

    [Theory]
    [InlineData("10.0.0.1")]
    [InlineData("192.168.1.1")]
    [InlineData("169.254.169.254")]
    [InlineData("168.63.129.16")]
    [InlineData("fe80::1")]
    [InlineData("::ffff:169.254.169.254")]
    public void Development_guard_still_blocks_private_and_platform_addresses(string address) =>
        Assert.False(AddressGuard.PublicOrLoopback.IsAllowed(IPAddress.Parse(address)));
}
