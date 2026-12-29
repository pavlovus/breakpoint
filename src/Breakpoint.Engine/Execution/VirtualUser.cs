using System.Diagnostics;
using Breakpoint.Engine.Metrics;
using Breakpoint.Engine.Safety;

namespace Breakpoint.Engine.Execution;

/// <summary>
/// One simulated user (§9.1): sends the steps in order, waits for each full response, thinks, repeats.
/// Owns its read buffer and timeout source, so a steady loop allocates only the request itself.
/// </summary>
internal sealed class VirtualUser
{
    private readonly LoadRunner.RunContext _run;

    /// <summary>Hard stop: run end, cancel, kill switch, or the 5 s after a graceful stop.</summary>
    private readonly CancellationTokenSource _hard;
    private readonly byte[] _buffer = new byte[16 * 1024];

    /// <summary>Extracted by the steps of the current iteration (F-16).</summary>
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

    /// <summary>The body of a step that extracts from it; created when the first such step runs, then reused.</summary>
    private MemoryStream? _body;
    private CancellationTokenSource _request;
    private volatile bool _stopRequested;

    public VirtualUser(LoadRunner.RunContext run)
    {
        _run = run;
        _hard = CancellationTokenSource.CreateLinkedTokenSource(run.RunToken);
        _request = CancellationTokenSource.CreateLinkedTokenSource(_hard.Token);
    }

    public Task Completion { get; private set; } = Task.CompletedTask;

    // Task.Run: the loop must not start synchronously on the scheduler's thread.
    public void Start() => Completion = Task.Run(LoopAsync);

    /// <summary>Graceful stop (ramp-down): finish the current iteration, but within 5 s.</summary>
    public void RequestStop()
    {
        _stopRequested = true;
        try
        {
            _hard.CancelAfter(LoadRunner.GracefulStopTimeout);
        }
        catch (ObjectDisposedException)
        {
            // Already finished.
        }
    }

    private async Task LoopAsync()
    {
        Interlocked.Increment(ref _run.ActiveVirtualUsers);
        try
        {
            while (!_stopRequested && !_hard.IsCancellationRequested)
            {
                _values.Clear();
                for (var i = 0; i < _run.Steps.Length; i++)
                {
                    var step = _run.Steps[i];
                    await _run.WaitForSlotAsync(_hard.Token).ConfigureAwait(false);

                    var (outcome, status, latency) = await SendAsync(step).ConfigureAwait(false);
                    if (outcome == RequestOutcome.Cancelled)
                    {
                        return;
                    }

                    _run.Recorder.Record(i, outcome, status, latency);

                    if (step.ThinkTime > TimeSpan.Zero)
                    {
                        await Task.Delay(step.ThinkTime, _run.Time, _hard.Token).ConfigureAwait(false);
                    }

                    // Later steps may need the values this one did not deliver: start over instead of sending them.
                    if (step.Values is not null && outcome is not (RequestOutcome.Success or RequestOutcome.BodyTooLarge))
                    {
                        break;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (_hard.IsCancellationRequested)
        {
            // Stopped while waiting for a slot or thinking.
        }
        catch (Exception ex)
        {
            // A bug must not leave load running unsupervised: stop the whole run.
            _run.Fail($"A virtual user stopped unexpectedly: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            Interlocked.Decrement(ref _run.ActiveVirtualUsers);
            _request.Dispose();
            _hard.Dispose();
        }
    }

    private async Task<(RequestOutcome Outcome, int Status, long LatencyMicroseconds)> SendAsync(PreparedStep step)
    {
        // Reuse the timeout source while it never fired; a fired one can't be reset.
        if (!_request.TryReset())
        {
            _request.Dispose();
            _request = CancellationTokenSource.CreateLinkedTokenSource(_hard.Token);
        }

        _request.CancelAfter(_run.RequestTimeout);
        var token = _request.Token;
        using var request = step.CreateRequest(_values);
        var status = 0;

        // FR-06 AC3: from just before SendAsync until the body has been read completely.
        var started = Stopwatch.GetTimestamp();
        try
        {
            using var response = await _run.Invoker.SendAsync(request, token).ConfigureAwait(false);
            status = (int)response.StatusCode;
            var keep = step.Values is { NeedsBody: true } && step.IsExpected(status) ? _body ??= new MemoryStream() : null;
            var tooLarge = await ReadBodyAsync(response, keep, token).ConfigureAwait(false);
            var latency = LoadRunner.RunContext.Microseconds(started, Stopwatch.GetTimestamp());

            // Reading the values is the agent's work, not the target's: after the latency was taken.
            var outcome = !step.IsExpected(status) ? RequestOutcome.HttpError
                : step.Values is not null && !ReadValues(step.Values, response, keep) ? RequestOutcome.ExtractionError
                : tooLarge ? RequestOutcome.BodyTooLarge
                : RequestOutcome.Success;
            return (outcome, status, latency);
        }
        catch (OperationCanceledException) when (_hard.IsCancellationRequested)
        {
            return (RequestOutcome.Cancelled, 0, 0);
        }
        catch (OperationCanceledException)
        {
            return (RequestOutcome.Timeout, status, LoadRunner.RunContext.Microseconds(started, Stopwatch.GetTimestamp()));
        }
        catch (HttpRequestException ex) when (ex.InnerException is BlockedAddressException blocked)
        {
            // The target now resolves to a private/metadata address: never "retry", stop the run.
            _run.Fail(blocked.Message);
            return (RequestOutcome.Cancelled, 0, 0);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            // Refused, reset, DNS failure, or the connection died while reading the body.
            return _hard.IsCancellationRequested
                ? (RequestOutcome.Cancelled, 0, 0)
                : (RequestOutcome.ConnectionError, status, 0);
        }
    }

    private bool ReadValues(ResponseValues values, HttpResponseMessage response, MemoryStream? body) =>
        values.TryRead(response, body is null ? default : body.GetBuffer().AsMemory(0, (int)body.Length), _values);

    /// <summary>
    /// Reads the body and discards it, or copies it to <paramref name="keep"/>; true when it is larger than the cap
    /// (reading stops there).
    /// </summary>
    private async Task<bool> ReadBodyAsync(HttpResponseMessage response, MemoryStream? keep, CancellationToken token)
    {
        keep?.SetLength(0);
        var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            long total = 0;
            while (true)
            {
                var read = await stream.ReadAsync(_buffer, token).ConfigureAwait(false);
                if (read == 0)
                {
                    return false;
                }

                keep?.Write(_buffer, 0, read);
                total += read;
                if (total > LoadRunner.MaxBodyBytes)
                {
                    return true;
                }
            }
        }
    }
}
