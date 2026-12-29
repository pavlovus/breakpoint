using System.Diagnostics;
using System.Diagnostics.Metrics;
using Breakpoint.Api.Data.Entities;
using Breakpoint.Api.Features.Agents;
using Breakpoint.Engine.Analysis;

namespace Breakpoint.Api.Infrastructure;

/// <summary>
/// The platform's own metrics (§16.1). Tags have few values on purpose: every combination is a time series of its
/// own, so run and user ids belong in logs, not here.
/// </summary>
public sealed class PlatformMetrics
{
    public const string MeterName = "Breakpoint";

    private readonly Counter<long> _runsStarted;
    private readonly Counter<long> _runsCompleted;
    private readonly Counter<long> _runsFailed;
    private readonly Counter<long> _verificationsFailed;
    private readonly Histogram<double> _ingest;

    public PlatformMetrics(IMeterFactory meters, AgentPresence presence, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(meters);
        ArgumentNullException.ThrowIfNull(presence);
        var meter = meters.Create(MeterName);
        _runsStarted = meter.CreateCounter<long>("runs.started", description: "Runs an agent started generating load for.");
        _runsCompleted = meter.CreateCounter<long>("runs.completed", description: "Runs that ran as planned, by verdict.");
        _runsFailed = meter.CreateCounter<long>("runs.failed", description: "Runs that did not run as planned, by reason (cancelled ones are not failures).");
        _verificationsFailed = meter.CreateCounter<long>("verification.failed", description: "Failed target ownership checks, by method.");
        _ingest = meter.CreateHistogram<double>("agent.metrics.ingest_ms", "ms", "Time to store one metrics batch.");
        // Measured when exported, so a silent agent shows as a growing number instead of a missing one.
        meter.CreateObservableGauge(
            "agent.heartbeat.lag_s",
            () => presence.All.Select(a => new Measurement<double>(
                Math.Max(0, (clock.GetUtcNow() - a.Value.At).TotalSeconds), new KeyValuePair<string, object?>("agent", a.Key.ToString()))),
            "s",
            "Seconds since an agent's last heartbeat; agents not heard from since the API started are absent.");
    }

    /// <summary>Counts a status a run has just been saved with.</summary>
    public void RunMovedTo(RunStatus status, RunVerdict? verdict, RunFailureReason? reason)
    {
        switch (status)
        {
            case RunStatus.Running:
                _runsStarted.Add(1);
                break;
            case RunStatus.Completed:
                _runsCompleted.Add(1, new KeyValuePair<string, object?>("verdict", verdict?.ToString()));
                break;
            case RunStatus.Failed:
                _runsFailed.Add(1, new KeyValuePair<string, object?>("reason", reason?.ToString()));
                break;
            case RunStatus.TimedOut:
                _runsFailed.Add(1, new KeyValuePair<string, object?>("reason", nameof(RunStatus.TimedOut)));
                break;
            default:
                break;
        }
    }

    public void BatchStored(TimeSpan elapsed) => _ingest.Record(elapsed.TotalMilliseconds);

    public void VerificationFailed(VerificationMethod method) =>
        _verificationsFailed.Add(1, new KeyValuePair<string, object?>("method", method.ToString()));
}

/// <summary>Spans for the steps a request's own telemetry does not tell apart (§16.1).</summary>
public static class PlatformActivities
{
    public const string SourceName = "Breakpoint";

    public static readonly ActivitySource Source = new(SourceName);
}
