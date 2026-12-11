using System.Net;

namespace Breakpoint.Engine.Safety;

/// <summary>A connection was refused because the host resolved to a non-public address.</summary>
public sealed class BlockedAddressException : Exception
{
    public BlockedAddressException(string host, IPAddress address)
        : base($"{host} resolves to {address}, which is not a public address. Only public targets can be tested.")
    {
        Host = host;
        Address = address;
    }

    public BlockedAddressException()
    {
        Host = string.Empty;
        Address = IPAddress.None;
    }

    public BlockedAddressException(string message)
        : base(message)
    {
        Host = string.Empty;
        Address = IPAddress.None;
    }

    public BlockedAddressException(string message, Exception innerException)
        : base(message, innerException)
    {
        Host = string.Empty;
        Address = IPAddress.None;
    }

    public string Host { get; }

    public IPAddress Address { get; }
}
