using System.Collections.Concurrent;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Breakpoint.Api.IntegrationTests.Infrastructure;

/// <summary>
/// A real Kestrel server on 127.0.0.1 with a random port, standing in for a customer's site.
/// Tests never send traffic beyond this machine (§18).
/// </summary>
public sealed class FakeTargetServer : IAsyncDisposable
{
    private readonly WebApplication _app;

    private FakeTargetServer(WebApplication app) => _app = app;

    /// <summary>What the site answers. Default: 404 for everything.</summary>
    public RequestDelegate Handler { get; set; } = context =>
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return Task.CompletedTask;
    };

    /// <summary>Paths requested so far, to prove what the platform did (or did not) fetch.</summary>
    public ConcurrentQueue<string> RequestedPaths { get; } = new();

    public int Port { get; private set; }

    public string HttpOrigin => $"http://127.0.0.1:{Port}";

    public static async Task<FakeTargetServer> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
        var app = builder.Build();
        var server = new FakeTargetServer(app);
        app.Run(context =>
        {
            server.RequestedPaths.Enqueue(context.Request.Path);
            return server.Handler(context);
        });
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.GetRequiredFeature<IServerAddressesFeature>().Addresses.Single();
        server.Port = new Uri(address).Port;
        return server;
    }

    /// <summary>
    /// Serves <paramref name="content"/> at the verification file path; everything else goes to
    /// <paramref name="site"/> (default: 404).
    /// </summary>
    public void ServeVerificationFile(string content, RequestDelegate? site = null) => Handler = async context =>
    {
        if (context.Request.Path == "/.well-known/breakpoint-verification.txt")
        {
            context.Response.ContentType = "text/plain";
            await context.Response.WriteAsync(content);
            return;
        }

        if (site is not null)
        {
            await site(context);
            return;
        }

        context.Response.StatusCode = StatusCodes.Status404NotFound;
    };

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
