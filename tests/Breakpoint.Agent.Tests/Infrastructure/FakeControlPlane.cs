using System.Collections.Concurrent;
using System.Net;
using System.Text.Json.Serialization;
using Breakpoint.Contracts.Agents;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Breakpoint.Agent.Tests.Infrastructure;

/// <summary>
/// The agent API of the control plane, scripted by the test: records every call and answers what the test
/// says. Uses the same request decompression middleware as the real API, so the gzip format is checked too.
/// </summary>
public sealed class FakeControlPlane : IAsyncDisposable
{
    private readonly WebApplication _app;

    private FakeControlPlane(WebApplication app) => _app = app;

    public ConcurrentQueue<AgentJob> Jobs { get; } = new();

    public ConcurrentQueue<MetricsBatch> Batches { get; } = new();

    public ConcurrentQueue<RunFinishedRequest> Finished { get; } = new();

    public ConcurrentQueue<HeartbeatRequest> Heartbeats { get; } = new();

    public ConcurrentQueue<string> AuthorizationHeaders { get; } = new();

    public bool StartedContinue { get; set; } = true;

    /// <summary>Decides the answer to each metrics post (call number starts at 1). Default: 200 continue=true.</summary>
    public Func<int, MetricsBatch, IResult> OnMetrics { get; set; } = (_, _) => Results.Ok(new ContinueResponse(true));

    public Uri Url { get; private set; } = null!;

    public static async Task<FakeControlPlane> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
        builder.Services.AddRequestDecompression();
        builder.Services.ConfigureHttpJsonOptions(json => json.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
        var app = builder.Build();
        var fake = new FakeControlPlane(app);
        var metricsCalls = 0;

        app.UseRequestDecompression();
        app.Use(async (context, next) =>
        {
            fake.AuthorizationHeaders.Enqueue(context.Request.Headers.Authorization.ToString());
            await next(context);
        });
        app.MapPost("/api/agent/jobs/next", () => fake.Jobs.TryDequeue(out var job) ? Results.Ok(job) : Results.NoContent());
        app.MapPost("/api/agent/heartbeat", (HeartbeatRequest heartbeat) =>
        {
            fake.Heartbeats.Enqueue(heartbeat);
            return Results.NoContent();
        });
        app.MapPost("/api/agent/runs/{id:guid}/started", (Guid id) => Results.Ok(new ContinueResponse(fake.StartedContinue)));
        app.MapPost("/api/agent/runs/{id:guid}/metrics", (Guid id, MetricsBatch batch) =>
        {
            fake.Batches.Enqueue(batch);
            return fake.OnMetrics(Interlocked.Increment(ref metricsCalls), batch);
        });
        app.MapPost("/api/agent/runs/{id:guid}/finished", (Guid id, RunFinishedRequest finished) =>
        {
            fake.Finished.Enqueue(finished);
            return Results.NoContent();
        });

        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.GetRequiredFeature<IServerAddressesFeature>().Addresses.Single();
        fake.Url = new Uri(address + "/");
        return fake;
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
