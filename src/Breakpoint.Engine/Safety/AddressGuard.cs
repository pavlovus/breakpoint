using System.Net;
using System.Net.Sockets;

namespace Breakpoint.Engine.Safety;

/// <summary>
/// Decides whether an IP address may receive traffic from Breakpoint (FR-12 AC2). Applied to the
/// addresses a host name actually resolves to, at connect time (<see cref="GuardedConnect"/>), so a
/// DNS answer that changes after validation ("DNS rebinding") is still caught.
/// </summary>
/// <remarks>
/// IPv4 is a block list of every special-purpose range (IANA registry). IPv6 is an allow list: only
/// global unicast (2000::/3) minus ranges that tunnel or embed IPv4 or are documentation-only;
/// everything else (loopback, ULA, link-local, multicast, NAT64, IPv4-compatible) is refused.
/// </remarks>
public sealed class AddressGuard
{
    private static readonly IPNetwork[] BlockedV4 =
    [
        IPNetwork.Parse("0.0.0.0/8"),         // "this network"
        IPNetwork.Parse("10.0.0.0/8"),        // RFC 1918 private
        IPNetwork.Parse("100.64.0.0/10"),     // CGNAT shared address space
        IPNetwork.Parse("127.0.0.0/8"),       // loopback
        IPNetwork.Parse("169.254.0.0/16"),    // link-local, includes Azure IMDS 169.254.169.254
        IPNetwork.Parse("172.16.0.0/12"),     // RFC 1918 private
        IPNetwork.Parse("192.0.0.0/24"),      // IETF protocol assignments
        IPNetwork.Parse("192.0.2.0/24"),      // TEST-NET-1 documentation
        IPNetwork.Parse("192.88.99.0/24"),    // deprecated 6to4 relay anycast
        IPNetwork.Parse("192.168.0.0/16"),    // RFC 1918 private
        IPNetwork.Parse("198.18.0.0/15"),     // benchmarking
        IPNetwork.Parse("198.51.100.0/24"),   // TEST-NET-2 documentation
        IPNetwork.Parse("203.0.113.0/24"),    // TEST-NET-3 documentation
        IPNetwork.Parse("224.0.0.0/4"),       // multicast
        IPNetwork.Parse("240.0.0.0/4"),       // reserved, includes broadcast 255.255.255.255
        IPNetwork.Parse("168.63.129.16/32"),  // Azure platform endpoint (WireServer, DNS, health probes)
    ];

    private static readonly IPNetwork GlobalUnicastV6 = IPNetwork.Parse("2000::/3");

    private static readonly IPNetwork[] BlockedInsideGlobalV6 =
    [
        IPNetwork.Parse("2001::/23"),         // IETF protocol assignments, includes Teredo 2001::/32
        IPNetwork.Parse("2001:db8::/32"),     // documentation
        IPNetwork.Parse("2002::/16"),         // 6to4: embeds an arbitrary (possibly private) IPv4 address
        IPNetwork.Parse("3fff::/20"),         // documentation (RFC 9637)
    ];

    private static readonly IPNetwork LoopbackV4 = IPNetwork.Parse("127.0.0.0/8");

    private readonly bool _allowLoopback;

    private AddressGuard(bool allowLoopback) => _allowLoopback = allowLoopback;

    /// <summary>The production guard: public addresses only.</summary>
    public static AddressGuard PublicOnly { get; } = new(allowLoopback: false);

    /// <summary>
    /// Also lets loopback through, for local development and tests against a server on this machine.
    /// Private ranges, link-local and IMDS stay blocked. Never used in Production (the API refuses to start).
    /// </summary>
    public static AddressGuard PublicOrLoopback { get; } = new(allowLoopback: true);

    public bool IsAllowed(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);

        // ::ffff:10.0.0.1 is the IPv4 address 10.0.0.1 on a dual-stack socket: judge the IPv4 form.
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        return address.AddressFamily switch
        {
            AddressFamily.InterNetwork => IsAllowedV4(address),
            AddressFamily.InterNetworkV6 => IsAllowedV6(address),
            _ => false,
        };
    }

    private bool IsAllowedV4(IPAddress address)
    {
        if (_allowLoopback && LoopbackV4.Contains(address))
        {
            return true;
        }

        foreach (var network in BlockedV4)
        {
            if (network.Contains(address))
            {
                return false;
            }
        }

        return true;
    }

    private bool IsAllowedV6(IPAddress address)
    {
        if (_allowLoopback && address.Equals(IPAddress.IPv6Loopback))
        {
            return true;
        }

        if (!GlobalUnicastV6.Contains(address))
        {
            return false;
        }

        foreach (var network in BlockedInsideGlobalV6)
        {
            if (network.Contains(address))
            {
                return false;
            }
        }

        return true;
    }
}
