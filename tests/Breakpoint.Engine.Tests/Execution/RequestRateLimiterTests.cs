using Breakpoint.Engine.Execution;

namespace Breakpoint.Engine.Tests.Execution;

public sealed class RequestRateLimiterTests
{
    private const long Frequency = 1_000_000; // 1 tick = 1 µs

    [Fact]
    public void The_first_request_goes_right_away_and_the_next_ones_are_spaced_by_one_over_the_rate()
    {
        var limiter = new RequestRateLimiter(100, Frequency); // one slot per 10 ms

        Assert.Equal(5_000_000, limiter.Reserve(5_000_000));
        Assert.Equal(5_010_000, limiter.Reserve(5_000_000));
        Assert.Equal(5_020_000, limiter.Reserve(5_000_100));
    }

    [Fact]
    public void Idle_time_does_not_build_up_a_burst()
    {
        var limiter = new RequestRateLimiter(100, Frequency);
        limiter.Reserve(0);

        // 10 s later: one request goes now, the second still waits a full interval.
        Assert.Equal(10_000_000, limiter.Reserve(10_000_000));
        Assert.Equal(10_010_000, limiter.Reserve(10_000_000));
    }

    [Fact]
    public async Task No_one_second_window_gets_more_than_rate_plus_one_slots_under_contention()
    {
        const int rate = 300;
        var limiter = new RequestRateLimiter(rate, Frequency);
        var slots = new System.Collections.Concurrent.ConcurrentBag<long>();

        // 16 threads all asking at the same instant, 3 000 reservations = 10 s of budget.
        await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(() =>
        {
            for (var i = 0; i < 3_000 / 16; i++)
            {
                slots.Add(limiter.Reserve(0));
            }
        })));

        var sorted = slots.Order().ToArray();
        Assert.Equal(sorted.Length, sorted.Distinct().Count());
        for (var i = 0; i + rate + 1 < sorted.Length; i++)
        {
            // rate + 2 consecutive slots must span at least one full second.
            Assert.True(sorted[i + rate + 1] - sorted[i] >= Frequency, $"window at {sorted[i]} holds more than {rate + 1} requests");
        }
    }

    [Fact]
    public void A_rate_that_does_not_divide_the_frequency_rounds_the_interval_up()
    {
        var limiter = new RequestRateLimiter(3, 10); // 3.33 ticks → 4

        limiter.Reserve(0);
        Assert.Equal(4, limiter.Reserve(0));
    }
}
