using System.Threading.Channels;
using Breakpoint.Contracts;
using Breakpoint.Contracts.Agents;
using Breakpoint.Engine.Execution;
using Microsoft.Extensions.Options;

namespace Breakpoint.Agent;

/// <summary>
/// Runs one job end to end (FR-06): acknowledge, generate load, stream metrics every ~1 s, report the end.
/// The control plane stays in charge: its answer <c>continue=false</c> stops the run within one batch, and
/// if it can't be reached for <see cref="AgentOptions.ControlPlaneUnreachableSeconds"/> the agent stops on
/// its own (no unsupervised load).
/// </summary>
public sealed partial class RunExecutor(
    ControlPlaneClient controlPlane,
    LoadRunner runner,
    AgentStatus status,
    AgentTelemetry telemetry,
    IOptions<AgentOptions> options,
    IOptions<SafetyLimits> localCaps,
    TimeProvider time,
    ILogger<RunExecutor> logger)
{
    /// <summary>A long backlog (after an outage) is sent in chunks of this many seconds.</summary>
    public const int MaxSecondsPerBatch = 60;

    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);

    public async Task ExecuteAsync(AgentJob job, CancellationToken stoppingToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        status.SetRunning(job.RunId);
        try
        {
            await ExecuteCoreAsync(job, stoppingToken);
        }
        finally
        {
            status.SetIdle();
        }
    }

    private async Task ExecuteCoreAsync(AgentJob job, CancellationToken stoppingToken)
    {
        var settings = options.Value;
        var startedAt = time.GetUtcNow();
        LogJobReceived(job.RunId, job.Scenario.PeakVirtualUsers, job.Scenario.PeakArrivalsPerSecond, job.Scenario.TotalDurationSeconds);

        bool start;
        try
        {
            start = await controlPlane.StartedAsync(job.RunId, stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Never generate load for a run the control plane doesn't know is running.
            LogStartFailed(ex, job.RunId);
            return;
        }

        if (!start)
        {
            await ReportFinishedAsync(job.RunId, new RunFinishedRequest(RunEndReason.Cancelled, null, false));
            return;
        }

        var caps = Tighter(localCaps.Value, job.Caps);
        var seconds = Channel.CreateUnbounded<IReadOnlyList<StepSecond>>(new UnboundedChannelOptions { SingleReader = true });
        using var stopRun = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var delivery = new DeliveryState();

        var posting = PostMetricsAsync(job.RunId, seconds.Reader, stopRun, delivery, settings);
        LoadRunResult result;
        try
        {
            result = Uri.TryCreate(job.Origin, UriKind.Absolute, out var origin)
                ? await runner.RunAsync(origin, job.Scenario, caps, new ChannelSink(seconds.Writer), stopRun.Token)
                : new LoadRunResult(RunEndReason.Failed, "The job's origin is not a valid URL.");
        }
        catch (Exception ex)
        {
            // Whatever went wrong, the control plane must hear that the run is over.
            result = new LoadRunResult(RunEndReason.Failed, $"The agent failed: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            seconds.Writer.TryComplete();
        }

        await posting;

        var finished = delivery switch
        {
            { Rejected: { } error } => new RunFinishedRequest(RunEndReason.Failed, error, delivery.Saturated),
            { Unreachable: true } => new RunFinishedRequest(
                RunEndReason.Failed, $"Control plane unreachable for more than {settings.ControlPlaneUnreachableSeconds} s; the agent stopped the run.", delivery.Saturated),
            { StopRequested: true } => new RunFinishedRequest(RunEndReason.Cancelled, null, delivery.Saturated),
            _ when stoppingToken.IsCancellationRequested => new RunFinishedRequest(RunEndReason.Failed, "The agent service was stopped during the run.", delivery.Saturated),
            _ => new RunFinishedRequest(result.Reason, result.Error, delivery.Saturated),
        };

        LogRunEnded(job.RunId, finished.Reason, finished.Error);
        AgentTelemetry.RunEnded(job, startedAt, finished);
        await ReportFinishedAsync(job.RunId, finished);
    }

    /// <summary>Defense in depth (FR-06 AC7): the agent never goes above its own caps, whatever the job says.</summary>
    public static SafetyLimits Tighter(SafetyLimits local, SafetyLimits job) => local with
    {
        MaxVirtualUsers = Math.Min(local.MaxVirtualUsers, job.MaxVirtualUsers),
        MaxRequestsPerSecond = Math.Min(local.MaxRequestsPerSecond, job.MaxRequestsPerSecond),
        MaxDurationSeconds = Math.Min(local.MaxDurationSeconds, job.MaxDurationSeconds),
    };

    /// <summary>
    /// Sends closed seconds as soon as they arrive. A failed post is retried with the same sequence number and
    /// the same rows (idempotent on the server); new seconds wait behind it.
    /// </summary>
    private async Task PostMetricsAsync(
        Guid runId, ChannelReader<IReadOnlyList<StepSecond>> reader, CancellationTokenSource stopRun, DeliveryState delivery, AgentOptions settings)
    {
        var cpu = new CpuSampler();
        var saturation = new SaturationDetector();
        long sequence = 0;
        var lastSuccess = time.GetTimestamp();
        long? runEndedAt = null;

        while (true)
        {
            var batch = new List<StepSecond>();
            var secondsInBatch = 0;
            if (!await reader.WaitToReadAsync(CancellationToken.None))
            {
                return; // run over, everything delivered
            }

            while (secondsInBatch < MaxSecondsPerBatch && reader.TryRead(out var second))
            {
                batch.AddRange(second);
                secondsInBatch++;
            }

            var cpuPercent = cpu.Sample();
            saturation.Add(cpuPercent);
            delivery.Saturated = saturation.Saturated;
            var metrics = new MetricsBatch(sequence, batch, Math.Round(cpuPercent, 1));

            while (true)
            {
                try
                {
                    using var attempt = new CancellationTokenSource(ControlPlaneClient.Timeout);
                    var sentAt = time.GetTimestamp();
                    var keepGoing = await controlPlane.PostMetricsAsync(runId, metrics, attempt.Token);
                    sequence++;
                    lastSuccess = time.GetTimestamp();
                    telemetry.BatchPosted(time.GetElapsedTime(sentAt, lastSuccess));
                    if (!keepGoing && !delivery.StopRequested)
                    {
                        delivery.StopRequested = true;
                        LogStopRequested(runId);
                        await stopRun.CancelAsync();
                    }

                    break;
                }
                catch (Exception ex) when (ControlPlaneClient.IsPermanent(ex))
                {
                    // Disabled agent, run reassigned, invalid batch: stop and don't keep knocking.
                    telemetry.BatchFailed();
                    delivery.Rejected = ex.Message;
                    LogMetricsRejected(ex, runId);
                    await stopRun.CancelAsync();
                    DrainWithoutSending(reader);
                    return;
                }
                catch (Exception ex)
                {
                    telemetry.BatchFailed();
                    LogMetricsPostFailed(runId, ex.Message);
                    var silentFor = time.GetElapsedTime(lastSuccess);
                    if (!delivery.Unreachable && silentFor > TimeSpan.FromSeconds(settings.ControlPlaneUnreachableSeconds))
                    {
                        delivery.Unreachable = true;
                        LogUnreachable(runId, silentFor.TotalSeconds);
                        await stopRun.CancelAsync();
                    }

                    // After the run stopped, the last seconds are worth a bounded number of retries only.
                    if (reader.Completion.IsCompleted || delivery.Unreachable)
                    {
                        runEndedAt ??= time.GetTimestamp();
                        if (time.GetElapsedTime(runEndedAt.Value) > TimeSpan.FromSeconds(settings.FinalDeliverySeconds))
                        {
                            DrainWithoutSending(reader);
                            return;
                        }
                    }

                    await Task.Delay(RetryDelay, time, CancellationToken.None);
                }
            }
        }
    }

    private static void DrainWithoutSending(ChannelReader<IReadOnlyList<StepSecond>> reader)
    {
        while (reader.TryRead(out _))
        {
        }
    }

    /// <summary>Best effort with retries; if it never arrives, the server's watchdog closes the run (AgentLost).</summary>
    private async Task ReportFinishedAsync(Guid runId, RunFinishedRequest finished)
    {
        var deadline = time.GetTimestamp() + (options.Value.FinalDeliverySeconds * time.TimestampFrequency);
        while (true)
        {
            try
            {
                using var attempt = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await controlPlane.FinishedAsync(runId, finished, attempt.Token);
                return;
            }
            catch (Exception ex)
            {
                if (ControlPlaneClient.IsPermanent(ex) || time.GetTimestamp() > deadline)
                {
                    LogFinishNotDelivered(ex, runId);
                    return;
                }

                await Task.Delay(RetryDelay, time, CancellationToken.None);
            }
        }
    }

    private sealed class DeliveryState
    {
        public volatile bool StopRequested;
        public volatile bool Unreachable;
        public volatile bool Saturated;
        public volatile string? Rejected;
    }

    private sealed class ChannelSink(ChannelWriter<IReadOnlyList<StepSecond>> writer) : IMetricsSink
    {
        public void Publish(IReadOnlyList<StepSecond> second)
        {
            if (!writer.TryWrite(second))
            {
                throw new InvalidOperationException("The metrics channel is closed.");
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Run {RunId}: job received ({VirtualUsers} VUs, {ArrivalsPerSecond} new users/s, {DurationSeconds} s)")]
    private partial void LogJobReceived(Guid runId, int virtualUsers, int? arrivalsPerSecond, int durationSeconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Run {RunId}: could not acknowledge the start; not generating load")]
    private partial void LogStartFailed(Exception exception, Guid runId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Run {RunId}: control plane asked to stop")]
    private partial void LogStopRequested(Guid runId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Run {RunId}: metrics post failed, retrying: {Error}")]
    private partial void LogMetricsPostFailed(Guid runId, string error);

    [LoggerMessage(Level = LogLevel.Error, Message = "Run {RunId}: control plane rejected the metrics; stopping")]
    private partial void LogMetricsRejected(Exception exception, Guid runId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Run {RunId}: control plane unreachable for {Seconds:0} s; stopping the run")]
    private partial void LogUnreachable(Guid runId, double seconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "Run {RunId} ended: {Reason} {Error}")]
    private partial void LogRunEnded(Guid runId, RunEndReason reason, string? error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Run {RunId}: the finish report could not be delivered")]
    private partial void LogFinishNotDelivered(Exception exception, Guid runId);
}
