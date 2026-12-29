using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Text;
using Breakpoint.Contracts;
using Breakpoint.Contracts.Agents;
using Breakpoint.Contracts.Scenarios;
using Breakpoint.Engine.Metrics;
using Breakpoint.Engine.Safety;
using Breakpoint.Engine.Scenarios;

namespace Breakpoint.Engine.Execution;

/// <summary>Receives one second of metrics (all steps) as soon as it is closed. Must not block.</summary>
public interface IMetricsSink
{
    void Publish(IReadOnlyList<StepSecond> second);
}

public sealed record LoadRunResult(RunEndReason Reason, string? Error);

/// <summary>
/// Executes one run (FR-06 AC2, §9.1). Closed model: a scheduler ticks every 100 ms and starts or stops virtual
/// users to follow the load profile; each virtual user loops over the steps. Open model: a dispatcher hands every
/// planned arrival to a free virtual user, which runs the steps once. Safety is
/// enforced here again, whatever the caller sent (FR-06 AC7): the scenario is validated against the caps,
/// requests stay on the origin, the requests/s cap is a shared rate limiter, every connection goes through
/// the SSRF guard and redirects are never followed.
/// </summary>
public sealed class LoadRunner(AddressGuard guard, TimeProvider? timeProvider = null)
{
    /// <summary>Response bodies are read (and discarded) up to this size (FR-06 AC3).</summary>
    public const int MaxBodyBytes = 1024 * 1024;

    /// <summary>A virtual user told to stop finishes its iteration within this time, then is cancelled (FR-06 AC2).</summary>
    public static readonly TimeSpan GracefulStopTimeout = TimeSpan.FromSeconds(5);

    public static readonly TimeSpan SchedulerTick = TimeSpan.FromMilliseconds(100);

    /// <summary>Connections are recycled so DNS changes of the target are picked up (§9.2).</summary>
    public static readonly TimeSpan PooledConnectionLifetime = TimeSpan.FromMinutes(2);

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    /// <summary>For tests only: their local HTTPS server has a self-signed certificate.</summary>
    internal RemoteCertificateValidationCallback? CertificateValidation { get; init; }

    /// <summary>
    /// Runs the scenario until its planned end, until <paramref name="cancellationToken"/> fires (→ Cancelled)
    /// or until a fatal problem (→ Failed: invalid plan, target resolves to a blocked address). In-flight
    /// requests at the end are cancelled and not counted.
    /// </summary>
    public async Task<LoadRunResult> RunAsync(
        Uri origin, ScenarioDefinition scenario, SafetyLimits caps, IMetricsSink sink, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(origin);
        ArgumentNullException.ThrowIfNull(scenario);
        ArgumentNullException.ThrowIfNull(caps);
        ArgumentNullException.ThrowIfNull(sink);

        if (Prepare(origin, scenario, caps, out var steps) is { } invalid)
        {
            return new LoadRunResult(RunEndReason.Failed, invalid);
        }

        var durationSeconds = Math.Min(scenario.TotalDurationSeconds, caps.MaxDurationSeconds);
        var open = scenario.LoadModel == LoadModel.Open;
        var maxUsers = open ? caps.MaxVirtualUsers : Math.Min(scenario.PeakVirtualUsers, caps.MaxVirtualUsers);
        var requestTimeout = TimeSpan.FromSeconds(scenario.RequestTimeoutSeconds);

        // One handler per run (§9.2): fresh connections for every run, pooled within it.
        using var handler = GuardedConnect.CreateHandler(guard, requestTimeout);
        // No tracing of load requests, whatever the host listens to: it costs CPU, and a traceparent header would make
        // the target record every request (its sampling follows the caller).
        handler.ActivityHeadersPropagator = null;
        handler.MaxConnectionsPerServer = Math.Max(1, maxUsers);
        handler.PooledConnectionLifetime = PooledConnectionLifetime;
        handler.AutomaticDecompression = DecompressionMethods.All;
        handler.EnableMultipleHttp2Connections = true;
        // The default refuses anything but ASCII, which would look like a connection error of the target.
        handler.RequestHeaderEncodingSelector = (_, _) => Encoding.UTF8;
        handler.SslOptions.RemoteCertificateValidationCallback = CertificateValidation;
        handler.ResponseDrainTimeout = TimeSpan.FromMilliseconds(100);
        using var invoker = new HttpMessageInvoker(handler, disposeHandler: false);
        using var runCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        var run = new RunContext(
            steps,
            new MetricsRecorder(steps.Length),
            new RequestRateLimiter(caps.MaxRequestsPerSecond, _time.TimestampFrequency),
            invoker,
            scenario.Http2,
            requestTimeout,
            _time,
            runCts);

        var start = _time.GetTimestamp();
        using var flushStop = new CancellationTokenSource();
        var flusher = FlushLoopAsync(run, sink, start, flushStop.Token);
        var all = new List<VirtualUser>();

        try
        {
            await (open
                ? DispatchArrivalsAsync(run, scenario.Stages, maxUsers, start, durationSeconds, all)
                : FollowProfileAsync(run, scenario.Stages, maxUsers, start, durationSeconds, all)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (runCts.IsCancellationRequested)
        {
            // Cancelled by the caller or by a fatal error: handled below.
        }
        finally
        {
            // End of the run: whatever is still in flight is cancelled and excluded from the statistics.
            await runCts.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(all.Select(u => u.Completion)).ConfigureAwait(false);
            all.ForEach(u => u.Dispose());
            await flushStop.CancelAsync().ConfigureAwait(false);
            var flushed = await flusher.ConfigureAwait(false);
            if (run.Recorder.HasPendingRequests())
            {
                PublishSafely(run, sink, run.Recorder.Flush(flushed, 0));
            }
        }

        if (run.FatalError is { } error)
        {
            return new LoadRunResult(RunEndReason.Failed, error);
        }

        return cancellationToken.IsCancellationRequested
            ? new LoadRunResult(RunEndReason.Cancelled, null)
            : new LoadRunResult(RunEndReason.Completed, null);
    }

    /// <summary>Closed model: keeps as many virtual users looping as the profile plans, until the planned end.</summary>
    private async Task FollowProfileAsync(
        RunContext run, IReadOnlyList<LoadStage> stages, int maxUsers, long start, int durationSeconds, List<VirtualUser> all)
    {
        var active = new Stack<VirtualUser>();
        while (_time.GetElapsedTime(start).TotalSeconds is var elapsed && elapsed < durationSeconds)
        {
            var target = Math.Min(LoadProfile.TargetVirtualUsersAt(stages, elapsed), maxUsers);
            while (active.Count < target)
            {
                var user = new VirtualUser(run);
                active.Push(user);
                all.Add(user);
                user.StartLoop();
            }

            // Ramp-down: newest first, each finishes its iteration (max 5 s).
            while (active.Count > target)
            {
                active.Pop().RequestStop();
            }

            await Task.Delay(SchedulerTick, _time, run.RunToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Open model (ADR-051): starts every planned arrival on time, or as soon as one of at most
    /// <paramref name="maxUsers"/> virtual users is free. Returns at the planned end.
    /// </summary>
    private async Task DispatchArrivalsAsync(
        RunContext run, IReadOnlyList<LoadStage> stages, int maxUsers, long start, int durationSeconds, List<VirtualUser> all)
    {
        using var end = new CancellationTokenSource(TimeSpan.FromSeconds(durationSeconds) - _time.GetElapsedTime(start), _time);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(run.RunToken, end.Token);
        var free = new SemaphoreSlim(maxUsers);
        var idle = new ConcurrentStack<VirtualUser>();
        void Done(VirtualUser user)
        {
            idle.Push(user);
            free.Release();
        }

        try
        {
            // True from the moment no user was free until the dispatcher has caught up with the plan again. Only then
            // is lateness the target's doing; otherwise it is this loop's timer.
            var behind = false;
            foreach (var arrival in LoadProfile.ArrivalTimes(stages))
            {
                var due = start + (long)(arrival * _time.TimestampFrequency);
                var wait = _time.GetElapsedTime(_time.GetTimestamp(), due);
                if (wait > TimeSpan.Zero)
                {
                    behind = false;
                    await Task.Delay(wait, _time, stop.Token).ConfigureAwait(false);
                }

                if (!free.Wait(0, CancellationToken.None))
                {
                    behind = true;
                    await free.WaitAsync(stop.Token).ConfigureAwait(false);
                }

                stop.Token.ThrowIfCancellationRequested();
                if (!idle.TryPop(out var user))
                {
                    user = new VirtualUser(run);
                    all.Add(user);
                }

                user.StartOnce(behind ? due : null, Done);
            }

            // The plan may end with a pause; users in progress go on until the end.
            await Task.Delay(Timeout.InfiniteTimeSpan, stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (end.IsCancellationRequested && !run.RunToken.IsCancellationRequested)
        {
            // The planned end.
        }
    }

    private static string? Prepare(Uri origin, ScenarioDefinition scenario, SafetyLimits caps, out PreparedStep[] steps)
    {
        steps = [];
        if (!origin.IsAbsoluteUri || (origin.Scheme != Uri.UriSchemeHttps && origin.Scheme != Uri.UriSchemeHttp)
            || origin.PathAndQuery != "/" || !string.IsNullOrEmpty(origin.UserInfo))
        {
            return $"{origin} is not a target origin (scheme, host and port only).";
        }

        var errors = ScenarioValidator.Validate(scenario, caps);
        if (errors.Count > 0)
        {
            var (key, messages) = errors.First();
            return $"The scenario is not allowed on this agent: {key} {messages[0]}".Trim();
        }

        try
        {
            steps = [.. scenario.Steps.Select(step => PreparedStep.Create(origin, step))];
            return null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or UriFormatException)
        {
            return ex.Message;
        }
    }

    /// <summary>Closes one second at every whole second after the start. Returns the number of seconds flushed.</summary>
    private async Task<int> FlushLoopAsync(RunContext run, IMetricsSink sink, long start, CancellationToken stop)
    {
        var second = 0;
        try
        {
            while (true)
            {
                var due = start + ((second + 1) * _time.TimestampFrequency);
                var wait = _time.GetElapsedTime(_time.GetTimestamp(), due);
                if (wait > TimeSpan.Zero)
                {
                    await Task.Delay(wait, _time, stop).ConfigureAwait(false);
                }

                PublishSafely(run, sink, run.Recorder.Flush(second, Volatile.Read(ref run.ActiveVirtualUsers)));
                second++;
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            return second;
        }
    }

    private static void PublishSafely(RunContext run, IMetricsSink sink, IReadOnlyList<StepSecond> rows)
    {
        try
        {
            sink.Publish(rows);
        }
        catch (Exception ex)
        {
            // Load without supervision is not allowed: if metrics can't go anywhere, the run stops.
            run.Fail($"Metrics could not be published: {ex.Message}");
        }
    }

    internal sealed class RunContext(
        PreparedStep[] steps,
        MetricsRecorder recorder,
        RequestRateLimiter limiter,
        HttpMessageInvoker invoker,
        bool http2,
        TimeSpan requestTimeout,
        TimeProvider time,
        CancellationTokenSource runCts)
    {
        private string? _fatalError;

        /// <summary>Virtual users currently looping (including ones finishing their last iteration).</summary>
        public int ActiveVirtualUsers;

        public PreparedStep[] Steps { get; } = steps;

        public MetricsRecorder Recorder { get; } = recorder;

        public HttpMessageInvoker Invoker { get; } = invoker;

        public bool Http2 { get; } = http2;

        public TimeSpan RequestTimeout { get; } = requestTimeout;

        public TimeProvider Time { get; } = time;

        public CancellationToken RunToken { get; } = runCts.Token;

        public string? FatalError => Volatile.Read(ref _fatalError);

        /// <summary>Stops the whole run; the first error wins.</summary>
        public void Fail(string error)
        {
            Interlocked.CompareExchange(ref _fatalError, error, null);
            try
            {
                runCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The run is already over.
            }
        }

        /// <summary>Waits for this request's slot under the requests/s cap.</summary>
        public Task WaitForSlotAsync(CancellationToken cancellationToken)
        {
            var now = Time.GetTimestamp();
            var slot = limiter.Reserve(now);
            return slot <= now ? Task.CompletedTask : Task.Delay(Time.GetElapsedTime(now, slot), Time, cancellationToken);
        }

        public static long Microseconds(long startTimestamp, long endTimestamp) =>
            Stopwatch.GetElapsedTime(startTimestamp, endTimestamp).Ticks / TimeSpan.TicksPerMicrosecond;
    }
}
