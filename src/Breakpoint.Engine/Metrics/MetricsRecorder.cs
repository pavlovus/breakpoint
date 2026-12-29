using Breakpoint.Contracts.Agents;

namespace Breakpoint.Engine.Metrics;

/// <summary>What happened to one request (FR-06 AC4).</summary>
public enum RequestOutcome
{
    /// <summary>Answered with the expected status (2xx/3xx when none is set).</summary>
    Success,

    /// <summary>Answered with an unexpected status.</summary>
    HttpError,

    /// <summary>No complete answer within the scenario's request timeout.</summary>
    Timeout,

    /// <summary>Refused, reset, DNS failure: no answer at all.</summary>
    ConnectionError,

    /// <summary>Expected status, but the body was cut at the read cap.</summary>
    BodyTooLarge,

    /// <summary>Expected status, but a value the step extracts for later steps is missing or unusable (F-16).</summary>
    ExtractionError,

    /// <summary>Stopped by the run itself (ramp-down, cancel). Excluded from all statistics.</summary>
    Cancelled,
}

/// <summary>
/// Per-second, per-step counters and latency histograms (§9.3, FR-06 AC5). Virtual users call
/// <see cref="Record"/> concurrently without locks; once per second a single flusher swaps in a fresh
/// interval and turns the old one into <see cref="StepSecond"/> rows. A request belongs to the second in
/// which it completed.
/// </summary>
/// <remarks>
/// The swap uses a writer/reader phaser: a writer announces itself on the interval it is about to write and
/// re-checks it is still the active one; the flusher, after the swap, waits until no writer is inside the
/// old interval. So no count is lost or lands in a second that was already sent, without a lock or a grace
/// period. Two intervals are reused, so a steady run allocates nothing per request and little per second.
/// </remarks>
public sealed class MetricsRecorder
{
    private readonly int _stepCount;
    private Interval _active;
    private Interval _spare;

    public MetricsRecorder(int stepCount)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(stepCount, 1);
        _stepCount = stepCount;
        _active = new Interval(stepCount);
        _spare = new Interval(stepCount);
    }

    /// <summary>Thread-safe, lock-free, allocation-free. <see cref="RequestOutcome.Cancelled"/> is ignored.</summary>
    public void Record(int stepIndex, RequestOutcome outcome, int statusCode, long latencyMicroseconds)
    {
        if (outcome == RequestOutcome.Cancelled)
        {
            return;
        }

        while (true)
        {
            var interval = Volatile.Read(ref _active);
            Interlocked.Increment(ref interval.Writers);
            if (ReferenceEquals(interval, Volatile.Read(ref _active)))
            {
                try
                {
                    interval.Steps[stepIndex].Record(outcome, statusCode, latencyMicroseconds);
                }
                finally
                {
                    Interlocked.Decrement(ref interval.Writers);
                }

                return;
            }

            // Swapped between the read and the announcement: this interval may already be read. Retry.
            Interlocked.Decrement(ref interval.Writers);
        }
    }

    /// <summary>
    /// Closes the current interval as <paramref name="second"/> and starts a new one. Must not be called
    /// concurrently with itself.
    /// </summary>
    public IReadOnlyList<StepSecond> Flush(int second, int activeVirtualUsers)
    {
        var closed = _active;
        var next = _spare;
        Interlocked.Exchange(ref _active, next); // full fence: writers from now on see `next`

        var spinner = default(SpinWait);
        while (Volatile.Read(ref closed.Writers) != 0)
        {
            spinner.SpinOnce();
        }

        var rows = new StepSecond[_stepCount];
        for (var i = 0; i < _stepCount; i++)
        {
            rows[i] = closed.Steps[i].ToRow(second, i, activeVirtualUsers);
        }

        closed.Reset();
        _spare = closed;
        return rows;
    }

    /// <summary>True when the current (not yet flushed) interval has at least one request.</summary>
    public bool HasPendingRequests()
    {
        foreach (var step in Volatile.Read(ref _active).Steps)
        {
            if (Volatile.Read(ref step.Requests) > 0)
            {
                return true;
            }
        }

        return false;
    }

    private sealed class Interval(int stepCount)
    {
        public readonly StepCounters[] Steps = [.. Enumerable.Range(0, stepCount).Select(_ => new StepCounters())];

        /// <summary>Writers currently inside this interval (phaser). Never reset.</summary>
        public int Writers;

        public void Reset()
        {
            foreach (var step in Steps)
            {
                step.Reset();
            }
        }
    }

    private sealed class StepCounters
    {
        /// <summary>Index = status code; 0 collects anything outside 100–599.</summary>
        private readonly int[] _statusCodes = new int[600];
        private readonly LatencyHistogram _histogram = new();

        public int Requests;
        private int _successes;
        private int _httpErrors;
        private int _timeouts;
        private int _connectionErrors;
        private int _bodyTooLarge;
        private int _extractionErrors;

        public void Record(RequestOutcome outcome, int statusCode, long latencyMicroseconds)
        {
            switch (outcome)
            {
                case RequestOutcome.Success:
                    Interlocked.Increment(ref _successes);
                    break;
                case RequestOutcome.HttpError:
                    Interlocked.Increment(ref _httpErrors);
                    break;
                case RequestOutcome.Timeout:
                    Interlocked.Increment(ref _timeouts);
                    break;
                case RequestOutcome.ConnectionError:
                    Interlocked.Increment(ref _connectionErrors);
                    break;
                case RequestOutcome.BodyTooLarge:
                    Interlocked.Increment(ref _bodyTooLarge);
                    break;
                case RequestOutcome.ExtractionError:
                    Interlocked.Increment(ref _extractionErrors);
                    break;
                default:
                    return;
            }

            if (statusCode != 0)
            {
                Interlocked.Increment(ref _statusCodes[statusCode is >= 100 and <= 599 ? statusCode : 0]);
            }

            // A connection error has no meaningful latency (a refused connect takes microseconds and would
            // make p50 look great); a timeout has: the user waited that long.
            if (outcome != RequestOutcome.ConnectionError)
            {
                _histogram.Record(latencyMicroseconds);
            }

            // Last, so a reader that sees Requests > 0 also sees the rest (Interlocked is a full fence).
            Interlocked.Increment(ref Requests);
        }

        public StepSecond ToRow(int second, int stepIndex, int activeVirtualUsers)
        {
            var codes = new Dictionary<int, int>();
            for (var code = 0; code < _statusCodes.Length; code++)
            {
                if (_statusCodes[code] != 0)
                {
                    codes[code] = _statusCodes[code];
                }
            }

            return new StepSecond
            {
                Second = second,
                StepIndex = stepIndex,
                ActiveVirtualUsers = activeVirtualUsers,
                Requests = Requests,
                Successes = _successes,
                HttpErrors = _httpErrors,
                Timeouts = _timeouts,
                ConnectionErrors = _connectionErrors,
                BodyTooLarge = _bodyTooLarge,
                ExtractionErrors = _extractionErrors,
                StatusCodes = codes,
                Histogram = _histogram.Encode(),
            };
        }

        public void Reset()
        {
            Array.Clear(_statusCodes);
            _histogram.Reset();
            Requests = 0;
            _successes = 0;
            _httpErrors = 0;
            _timeouts = 0;
            _connectionErrors = 0;
            _bodyTooLarge = 0;
            _extractionErrors = 0;
        }
    }
}
