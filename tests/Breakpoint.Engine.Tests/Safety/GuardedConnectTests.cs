using System.Net;
using System.Net.Sockets;
using Breakpoint.Engine.Safety;

namespace Breakpoint.Engine.Tests.Safety;

/// <summary>Real sockets, loopback only: no test traffic ever leaves this machine (§18).</summary>
public sealed class GuardedConnectTests : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

    public GuardedConnectTests() => _listener.Start();

    private int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("localhost")]
    public async Task Connecting_to_loopback_is_refused_by_the_public_guard(string host)
    {
        var error = await Assert.ThrowsAsync<BlockedAddressException>(
            () => GuardedConnect.ConnectAsync(AddressGuard.PublicOnly, new DnsEndPoint(host, Port), Ct).AsTask());

        Assert.True(IPAddress.IsLoopback(error.Address));
    }

    [Fact]
    public async Task Connecting_to_loopback_works_with_the_development_guard()
    {
        await using var stream = await GuardedConnect.ConnectAsync(
            AddressGuard.PublicOrLoopback, new DnsEndPoint("127.0.0.1", Port), Ct);
        using var accepted = await _listener.AcceptTcpClientAsync(Ct);

        Assert.True(accepted.Connected);
    }

    [Fact]
    public async Task Http_client_with_guarded_handler_never_reaches_a_blocked_address()
    {
        using var handler = GuardedConnect.CreateHandler(AddressGuard.PublicOnly, TimeSpan.FromSeconds(2));
        using var client = new HttpClient(handler);

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync($"http://localhost:{Port}/", Ct));

        Assert.IsType<BlockedAddressException>(error.InnerException);
        Assert.False(_listener.Pending());
    }

    [Fact]
    public void Guarded_handler_does_not_follow_redirects_or_use_a_proxy()
    {
        using var handler = GuardedConnect.CreateHandler(AddressGuard.PublicOnly, TimeSpan.FromSeconds(2));

        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseProxy);
        Assert.False(handler.UseCookies);
    }

    public void Dispose() => _listener.Dispose();
}
