using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Breakpoint.Agent.Tests.Infrastructure;

/// <summary>
/// A real Kestrel server on 127.0.0.1 with controllable latency and answers (§18). Tests never send traffic
/// beyond this machine. Routes:
/// <c>/delay/{ms}</c> answers 200 after the delay, <c>/status/{code}</c>, <c>/redirect</c> → 302 to
/// <c>/landing</c>, <c>/big/{bytes}</c> sends a body of that size,
/// <c>/echo</c> answers with the request body as JSON, <c>/ticket</c> with a new number every time, anything else 200 "ok".
/// </summary>
public sealed class TestTargetServer : IAsyncDisposable
{
    private readonly WebApplication _app;

    private TestTargetServer(WebApplication app) => _app = app;

    /// <summary>Arrival timestamps (<see cref="Stopwatch.GetTimestamp"/>) of every request.</summary>
    public ConcurrentQueue<(long Timestamp, string Path)> Requests { get; } = new();

    /// <summary>What each request looked like on the wire (raw target, headers, body).</summary>
    public ConcurrentQueue<ReceivedRequest> Details { get; } = new();

    /// <summary>Protocol (e.g. <c>HTTP/2</c>) by connection id.</summary>
    public ConcurrentDictionary<string, string> Connections { get; } = new();

    public sealed record ReceivedRequest(string RawTarget, IReadOnlyDictionary<string, string> Headers, string Body);

    private int _tickets;

    public Uri Origin { get; private set; } = null!;

    public int Count(string path) => Requests.Count(r => r.Path == path);

    public static async Task<TestTargetServer> StartAsync(HttpProtocols? https = null)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(kestrel =>
        {
            kestrel.Listen(IPAddress.Loopback, 0, listen =>
            {
                if (https is { } protocols)
                {
                    listen.Protocols = protocols;
                    listen.UseHttps(SelfSignedCertificate());
                }
            });
            kestrel.Limits.MaxConcurrentConnections = null;
            kestrel.Limits.MaxRequestLineSize = 64 * 1024;
            kestrel.RequestHeaderEncodingSelector = _ => Encoding.UTF8;
        });
        var app = builder.Build();
        var server = new TestTargetServer(app);
        app.Run(context => server.HandleAsync(context));
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.GetRequiredFeature<IServerAddressesFeature>().Addresses.Single();
        server.Origin = new Uri(new Uri(address).GetLeftPart(UriPartial.Authority) + "/");
        return server;
    }

    private static X509Certificate2 SelfSignedCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        // Through PKCS#12: macOS can't use the in-memory key of a fresh certificate for TLS.
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pkcs12), null);
    }

    private async Task HandleAsync(HttpContext context)
    {
        var path = context.Request.Path.Value ?? "/";
        Requests.Enqueue((Stopwatch.GetTimestamp(), path));
        Connections[context.Connection.Id] = context.Request.Protocol;
        using var reader = new StreamReader(context.Request.Body);
        var body = await reader.ReadToEndAsync(context.RequestAborted);
        Details.Enqueue(new ReceivedRequest(
            context.Features.GetRequiredFeature<IHttpRequestFeature>().RawTarget,
            context.Request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase),
            body));
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);

        switch (segments)
        {
            case ["delay", var ms]:
                await Task.Delay(int.Parse(ms, System.Globalization.CultureInfo.InvariantCulture), context.RequestAborted);
                await context.Response.WriteAsync("ok", context.RequestAborted);
                break;
            case ["status", var code]:
                context.Response.StatusCode = int.Parse(code, System.Globalization.CultureInfo.InvariantCulture);
                break;
            case ["echo"]:
                context.Response.ContentType = "application/json; charset=utf-8";
                await context.Response.WriteAsync(body, context.RequestAborted);
                break;
            case ["ticket"]:
                await context.Response.WriteAsync($$"""{"ticket":{{Interlocked.Increment(ref _tickets)}}}""", context.RequestAborted);
                break;
            case ["redirect"]:
                context.Response.Redirect("/landing");
                break;
            case ["big", var bytes]:
                var remaining = int.Parse(bytes, System.Globalization.CultureInfo.InvariantCulture);
                var chunk = new byte[64 * 1024];
                while (remaining > 0 && !context.RequestAborted.IsCancellationRequested)
                {
                    var size = Math.Min(chunk.Length, remaining);
                    await context.Response.Body.WriteAsync(chunk.AsMemory(0, size), context.RequestAborted);
                    remaining -= size;
                }

                break;
            default:
                await context.Response.WriteAsync("ok", context.RequestAborted);
                break;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
