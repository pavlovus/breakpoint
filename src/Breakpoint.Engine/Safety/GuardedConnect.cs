using System.Net;
using System.Net.Sockets;

namespace Breakpoint.Engine.Safety;

/// <summary>
/// The only way Breakpoint opens outbound connections to targets (agent load traffic and the
/// verifier alike, FR-03 AC5). Resolves the host itself, refuses if <b>any</b> resolved address is
/// blocked, then connects to exactly the addresses it checked, so there is no second DNS lookup an
/// attacker could answer differently.
/// </summary>
public static class GuardedConnect
{
    /// <summary>
    /// An <see cref="HttpMessageHandler"/> for target traffic: guarded connects, no redirects (FR-12 AC3),
    /// no cookies, no system proxy (a proxy would connect on our behalf and bypass the guard).
    /// </summary>
    public static SocketsHttpHandler CreateHandler(AddressGuard guard, TimeSpan connectTimeout) => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        ConnectTimeout = connectTimeout,
        ConnectCallback = (context, cancellationToken) => ConnectAsync(guard, context.DnsEndPoint, cancellationToken),
    };

    public static async ValueTask<Stream> ConnectAsync(AddressGuard guard, DnsEndPoint endpoint, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(guard);
        ArgumentNullException.ThrowIfNull(endpoint);

        var addresses = IPAddress.TryParse(endpoint.Host, out var literal)
            ? [literal]
            : await Dns.GetHostAddressesAsync(endpoint.Host, cancellationToken).ConfigureAwait(false);

        if (addresses.Length == 0)
        {
            throw new SocketException((int)SocketError.HostNotFound);
        }

        // All or nothing: a name with one public and one private record is refused, otherwise the OS
        // could pick the private one.
        foreach (var address in addresses)
        {
            if (!guard.IsAllowed(address))
            {
                throw new BlockedAddressException(endpoint.Host, address);
            }
        }

        // Dual-mode socket: connects to IPv4 and IPv6 addresses alike.
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(addresses, endpoint.Port, cancellationToken).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
