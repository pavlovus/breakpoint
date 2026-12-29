using System.Diagnostics;
using System.Diagnostics.Metrics;
using Azure.Monitor.OpenTelemetry.Exporter;
using Breakpoint.Contracts.Agents;
using OpenTelemetry.Resources;

namespace Breakpoint.Agent;

/// <summary>
/// The agent's own metrics and one span per run (F-20, §16.1). Never one item per load request: that would flood the
/// daily ingestion cap and slow the load generator down.
/// </summary>
public sealed class AgentTelemetry
{
    public const string Name = "Breakpoint.Agent";

    /// <summary>The Application Insights "cloud role name".</summary>
    public const string RoleName = "breakpoint-agent";

    private static readonly ActivitySource Source = new(Name);

    private readonly Gauge<double> _cpu;
    private readonly Gauge<long> _memory;
    private readonly Gauge<int> _sockets;
    private readonly Histogram<double> _post;
    private readonly Counter<long> _postsFailed;

    public AgentTelemetry(IMeterFactory meters)
    {
        ArgumentNullException.ThrowIfNull(meters);
        var meter = meters.Create(Name);
        _cpu = meter.CreateGauge<double>("agent.cpu_percent", "%", "CPU of the agent process; all cores = 100 %.");
        _memory = meter.CreateGauge<long>("agent.memory_mb", "MB", "Working set of the agent process.");
        _sockets = meter.CreateGauge<int>("agent.open_sockets", description: "TCP connections of the machine.");
        _post = meter.CreateHistogram<double>("agent.metrics.post_ms", "ms", "Round trip of one metrics batch to the control plane.");
        _postsFailed = meter.CreateCounter<long>("agent.metrics.post_failed", description: "Metrics posts that failed and were retried or given up.");
    }

    public void Heartbeat(HeartbeatRequest heartbeat)
    {
        ArgumentNullException.ThrowIfNull(heartbeat);
        _cpu.Record(heartbeat.CpuPercent);
        _memory.Record(heartbeat.MemoryMb);
        if (heartbeat.OpenSockets >= 0)
        {
            _sockets.Record(heartbeat.OpenSockets);
        }
    }

    public void BatchPosted(TimeSpan elapsed) => _post.Record(elapsed.TotalMilliseconds);

    public void BatchFailed() => _postsFailed.Add(1);

    /// <summary>
    /// Written after the run, with its real start time. A span that is open <i>during</i> the run would be the current
    /// activity of the load, and HttpClient would then do tracing work for every request.
    /// </summary>
    public static void RunEnded(AgentJob job, DateTimeOffset startedAt, RunFinishedRequest finished)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(finished);
        using var activity = Source.StartActivity(ActivityKind.Internal, startTime: startedAt, name: "run");
        activity?.SetTag("run.id", job.RunId.ToString());
        activity?.SetTag("run.reason", finished.Reason.ToString());
        activity?.SetTag("run.agent_saturated", finished.AgentSaturated);
        if (finished.Reason == RunEndReason.Failed)
        {
            activity?.SetStatus(ActivityStatusCode.Error, finished.Error);
        }
    }
}

public static class AgentTelemetryExtensions
{
    /// <summary>
    /// Logs, metrics and run spans → Application Insights; without a connection string they go nowhere (journald
    /// still has the logs). No HTTP instrumentation: it would record the load requests too.
    /// </summary>
    public static void AddAgentTelemetry(this IHostApplicationBuilder builder)
    {
        builder.Services.AddSingleton<AgentTelemetry>();
        var connectionString = builder.Configuration["APPLICATIONINSIGHTS_CONNECTION_STRING"];
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(AgentTelemetry.RoleName, serviceVersion: AgentVersion.Current))
            .WithMetrics(metrics => metrics.AddMeter(AgentTelemetry.Name).AddAzureMonitorMetricExporter(o => o.ConnectionString = connectionString))
            .WithTracing(tracing => tracing.AddSource(AgentTelemetry.Name).AddAzureMonitorTraceExporter(o => o.ConnectionString = connectionString))
            .WithLogging(logging => logging.AddAzureMonitorLogExporter(o => o.ConnectionString = connectionString));
    }
}
