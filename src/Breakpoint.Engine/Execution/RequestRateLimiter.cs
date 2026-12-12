namespace Breakpoint.Engine.Execution;

/// <summary>
/// The requests/s cap across all virtual users of a run (FR-06 AC7, §9.4), as a token bucket without
/// burst in its "virtual scheduling" form (GCRA): every request reserves the next free slot, slots are
/// 1/rate apart. Lock-free (one compare-and-swap), and pure: time comes in as a timestamp, so the math is
/// testable without waiting.
/// </summary>
/// <remarks>
/// No burst on purpose: after an idle phase a bucket with capacity would let a burst through above the
/// cap. Spacing every request means no 1-second window ever holds more than rate + 1 requests.
/// </remarks>
public sealed class RequestRateLimiter
{
    private readonly long _intervalTicks;
    private long _nextFreeSlot;

    /// <param name="requestsPerSecond">The cap.</param>
    /// <param name="timestampFrequency">Ticks per second of the timestamps passed to <see cref="Reserve"/>.</param>
    public RequestRateLimiter(int requestsPerSecond, long timestampFrequency)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(requestsPerSecond, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(timestampFrequency, 1);
        // Rounded up: a slightly longer interval can only lower the rate, never exceed the cap.
        _intervalTicks = (timestampFrequency + requestsPerSecond - 1) / requestsPerSecond;
        _nextFreeSlot = long.MinValue;
    }

    /// <summary>Reserves a slot and returns when the request may be sent (≤ <paramref name="now"/> = right away).</summary>
    public long Reserve(long now)
    {
        while (true)
        {
            var next = Volatile.Read(ref _nextFreeSlot);
            var slot = Math.Max(next, now);
            if (Interlocked.CompareExchange(ref _nextFreeSlot, slot + _intervalTicks, next) == next)
            {
                return slot;
            }
        }
    }
}
