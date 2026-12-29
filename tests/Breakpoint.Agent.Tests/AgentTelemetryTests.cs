using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using Breakpoint.Agent.Tests.Infrastructure;
using Breakpoint.Contracts;
using Breakpoint.Contracts.Agents;
using Breakpoint.Contracts.Scenarios;
using Breakpoint.Engine.Execution;
using Breakpoint.Engine.Safety;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Breakpoint.Agent.Tests;

/// <summary>F-20: what the agent sends to Application Insights, checked against an ingestion endpoint on this machine.</summary>
public sealed class AgentTelemetryTests : IAsyncLifetime
{
    private readonly ConcurrentQueue<string> _ingested = new();
    private TestTargetServer _target = null!;
    private FakeControlPlane _controlPlane = null!;
    private WebApplication _ingestion = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        // The exporter's report about itself goes to Microsoft; tests send nothing outside this machine.
        Environment.SetEnvironmentVariable("APPLICATIONINSIGHTS_STATSBEAT_DISABLED", "true");
        _target = await TestTargetServer.StartAsync();
        _controlPlane = await FakeControlPlane.StartAsync();

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
        builder.Services.AddRequestDecompression();
        _ingestion = builder.Build();
        _ingestion.UseRequestDecompression();
        _ingestion.Run(async context =>
        {
            using var reader = new StreamReader(context.Request.Body);
            var lines = (await reader.ReadToEndAsync(context.RequestAborted)).Split('\n', StringSplitOptions.RemoveEmptyEntries);
            foreach (var line in lines)
            {
                _ingested.Enqueue(line);
            }

            await context.Response.WriteAsJsonAsync(new { itemsReceived = lines.Length, itemsAccepted = lines.Length, errors = Array.Empty<object>() });
        });
        await _ingestion.StartAsync(Ct);
    }

    public async ValueTask DisposeAsync()
    {
        await _ingestion.DisposeAsync();
        await _controlPlane.DisposeAsync();
        await _target.DisposeAsync();
    }

    [Fact]
    public async Task A_run_becomes_one_span_a_few_metrics_and_logs_but_nothing_per_request()
    {
        var job = Job();
        using (var host = await StartAgentAsync($"InstrumentationKey={Guid.NewGuid()};IngestionEndpoint={_ingestion.Urls.Single()}/"))
        {
            host.Services.GetRequiredService<AgentTelemetry>().Heartbeat(new HeartbeatRequest("1", 12.5, 80, 7, null));
            await host.Services.GetRequiredService<RunExecutor>().ExecuteAsync(job, Ct);
            await host.StopAsync(Ct);
        }

        var all = string.Join('\n', _ingested);
        Assert.NotEmpty(_ingested);
        Assert.All(_ingested, item => Assert.Contains($"\"ai.cloud.role\":\"{AgentTelemetry.RoleName}\"", item, StringComparison.Ordinal));
        var span = Assert.Single(_ingested, item => item.Contains("RemoteDependencyData", StringComparison.Ordinal));
        Assert.Contains(job.RunId.ToString(), span, StringComparison.Ordinal);
        Assert.Contains("Completed", span, StringComparison.Ordinal);
        foreach (var metric in new[] { "agent.cpu_percent", "agent.memory_mb", "agent.open_sockets", "agent.metrics.post_ms" })
        {
            Assert.Contains(metric, all, StringComparison.Ordinal);
        }

        Assert.Contains("job received", all, StringComparison.Ordinal);
        Assert.True(_target.Requests.Count > 50, $"only {_target.Requests.Count} load requests");
        Assert.True(_ingested.Count < 20, $"{_ingested.Count} telemetry items for one short run");
        Assert.DoesNotContain("s3cret", all, StringComparison.Ordinal);
        Assert.DoesNotContain("target-password", all, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_a_connection_string_nothing_is_exported_and_runs_work()
    {
        using var host = await StartAgentAsync(connectionString: null);

        await host.Services.GetRequiredService<RunExecutor>().ExecuteAsync(Job(), Ct);

        Assert.Equal(RunEndReason.Completed, Assert.Single(_controlPlane.Finished).Reason);
        Assert.Empty(_ingested);
    }

    [Fact]
    public async Task Load_requests_carry_no_trace_context_even_when_something_is_tracing()
    {
        using var listener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
        };
        ActivitySource.AddActivityListener(listener);
        using var current = new Activity("something is current").Start();

        await new LoadRunner(AddressGuard.PublicOrLoopback).RunAsync(_target.Origin, Job().Scenario, SafetyLimits.Default, new CollectingSink(), Ct);

        Assert.NotEmpty(_target.Details);
        Assert.All(_target.Details, request => Assert.False(request.Headers.ContainsKey("traceparent")));
    }

    private AgentJob Job() => new(
        Guid.NewGuid(),
        _target.Origin.GetLeftPart(UriPartial.Authority),
        new ScenarioDefinition
        {
            Steps = [new ScenarioStep { Name = "home", Path = "/delay/5", Headers = [new StepHeader("X-Key", "target-password")] }],
            Stages = [new LoadStage(1, 2), new LoadStage(1, 2)],
        },
        SafetyLimits.Default);

    /// <summary>The agent's services as Program.cs wires them, without the polling loop.</summary>
    private async Task<IHost> StartAgentAsync(string? connectionString)
    {
        var options = new AgentOptions { ControlPlaneUrl = _controlPlane.Url, Id = Guid.NewGuid(), Secret = "s3cret", AllowLoopbackTargets = true };
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Configuration["APPLICATIONINSIGHTS_CONNECTION_STRING"] = connectionString;
        var http = new HttpClient();
        ControlPlaneClient.Configure(http, options);
        builder.Services.AddSingleton(Microsoft.Extensions.Options.Options.Create(options));
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton(new AgentStatus(options));
        builder.Services.AddSingleton(new LoadRunner(AddressGuard.PublicOrLoopback));
        builder.Services.AddSingleton(new ControlPlaneClient(http));
        builder.Services.AddSingleton<RunExecutor>();
        builder.AddAgentTelemetry();
        var host = builder.Build();
        await host.StartAsync(Ct);
        return host;
    }
}
