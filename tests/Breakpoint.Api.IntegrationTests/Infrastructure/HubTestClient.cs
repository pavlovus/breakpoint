using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Breakpoint.Api.IntegrationTests.Infrastructure;

/// <summary>
/// Speaks the SignalR JSON hub protocol over a raw WebSocket to the in-memory server, as a browser on the run page
/// does: the real cookie auth, groups and server pushes, without adding the SignalR client package. Messages are
/// JSON objects ending with the record separator 0x1E; type 1 = invocation, 3 = completion, 6 = ping, 7 = close.
/// </summary>
public sealed class HubTestClient : IAsyncDisposable
{
    private const char RecordSeparator = '\u001e';
    private readonly WebSocket _socket;
    private readonly Channel<JsonElement> _messages = Channel.CreateUnbounded<JsonElement>();
    private readonly Task _reader;
    private int _invocationId;

    private HubTestClient(WebSocket socket)
    {
        _socket = socket;
        _reader = Task.Run(ReadLoopAsync);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Connects with the cookies of a logged-in browser client (none = anonymous) and completes the handshake.</summary>
    public static async Task<HubTestClient> ConnectAsync<T>(WebApplicationFactory<T> factory, CookieContainer? cookies)
        where T : class
    {
        var client = factory.Server.CreateWebSocketClient();
        var cookieHeader = cookies?.GetCookieHeader(new Uri("https://localhost"));
        client.ConfigureRequest = request =>
        {
            if (!string.IsNullOrEmpty(cookieHeader))
            {
                request.Headers.Cookie = cookieHeader;
            }
        };

        var socket = await client.ConnectAsync(new Uri("ws://localhost/hubs/runs"), Ct);
        var hub = new HubTestClient(socket);
        await hub.SendAsync(new { protocol = "json", version = 1 });
        var handshake = await hub.ReceiveAsync();
        Assert.False(handshake.TryGetProperty("error", out var error), error.ToString());
        return hub;
    }

    /// <summary>Invokes a hub method and waits for its completion; returns the error message, or null on success.</summary>
    public async Task<string?> InvokeAsync(string target, params object[] arguments)
    {
        var id = Interlocked.Increment(ref _invocationId).ToString(System.Globalization.CultureInfo.InvariantCulture);
        await SendAsync(new { type = 1, invocationId = id, target, arguments });
        while (true)
        {
            var message = await ReceiveAsync();
            if (message.GetProperty("type").GetInt32() == 3 && message.GetProperty("invocationId").GetString() == id)
            {
                return message.TryGetProperty("error", out var error) ? error.GetString() : null;
            }
        }
    }

    /// <summary>The arguments of the next server push of <paramref name="target"/>; pings and other pushes are skipped.</summary>
    public async Task<JsonElement> NextAsync(string target, TimeSpan? timeout = null)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cts.CancelAfter(timeout ?? TimeSpan.FromSeconds(10));
        while (true)
        {
            var message = await ReceiveAsync(cts.Token);
            if (message.GetProperty("type").GetInt32() == 1 && message.GetProperty("target").GetString() == target)
            {
                return message.GetProperty("arguments");
            }
        }
    }

    /// <summary>True if a push of <paramref name="target"/> arrives within <paramref name="wait"/>.</summary>
    public async Task<bool> ReceivesAsync(string target, TimeSpan wait)
    {
        try
        {
            await NextAsync(target, wait);
            return true;
        }
        catch (OperationCanceledException) when (!Ct.IsCancellationRequested)
        {
            return false;
        }
    }

    private Task SendAsync(object message)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(message) + RecordSeparator);
        return _socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, Ct);
    }

    private async Task<JsonElement> ReceiveAsync(CancellationToken cancellationToken = default) =>
        await _messages.Reader.ReadAsync(cancellationToken == default ? Ct : cancellationToken);

    private async Task ReadLoopAsync()
    {
        var buffer = new byte[64 * 1024];
        var pending = new StringBuilder();
        try
        {
            while (_socket.State == WebSocketState.Open)
            {
                var result = await _socket.ReceiveAsync(buffer, CancellationToken.None);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    break;
                }

                pending.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
                var text = pending.ToString();
                var end = text.LastIndexOf(RecordSeparator);
                if (end < 0)
                {
                    continue;
                }

                foreach (var frame in text[..end].Split(RecordSeparator))
                {
                    await _messages.Writer.WriteAsync(JsonDocument.Parse(frame).RootElement.Clone());
                }

                pending.Clear().Append(text[(end + 1)..]);
            }
        }
        catch (WebSocketException)
        {
            // The server went away (test over).
        }
        finally
        {
            _messages.Writer.TryComplete();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_socket.State == WebSocketState.Open)
        {
            await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        }

        await _reader.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None).ContinueWith(_ => { }, TaskScheduler.Default);
        _socket.Dispose();
    }
}
