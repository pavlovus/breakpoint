using Breakpoint.Contracts.Scenarios;
using Breakpoint.Engine.Execution;

namespace Breakpoint.Engine.Tests.Execution;

public sealed class LoadProfileTests
{
    // Ramp 0 → 10 in 10 s, hold 10 for 20 s, ramp down to 0 in 10 s.
    private static readonly LoadStage[] Stages = [new(10, 10), new(20, 10), new(10, 0)];

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, 0)]
    [InlineData(2.5, 2.5)]
    [InlineData(10, 10)]
    [InlineData(25, 10)]
    [InlineData(30, 10)]
    [InlineData(35, 5)]
    [InlineData(40, 0)]
    [InlineData(41, 0)]
    public void Stages_ramp_linearly_from_the_previous_level(double elapsed, double expected) =>
        Assert.Equal(expected, LoadProfile.VirtualUsersAt(Stages, elapsed), precision: 9);

    [Fact]
    public void A_step_up_inside_a_stage_starts_from_the_previous_target()
    {
        LoadStage[] stages = [new(30, 20), new(60, 20), new(30, 60)];

        Assert.Equal(20, LoadProfile.VirtualUsersAt(stages, 90), precision: 9);
        Assert.Equal(40, LoadProfile.VirtualUsersAt(stages, 105), precision: 9);
        Assert.Equal(60, LoadProfile.VirtualUsersAt(stages, 120), precision: 9);
    }

    [Theory]
    [InlineData(0.4, 0)]    // ramp of 1 VU per second
    [InlineData(0.5, 1)]    // 0.5 VU rounds up
    [InlineData(1.49, 1)]
    [InlineData(9.6, 10)]
    public void Whole_virtual_users_round_to_the_nearest(double elapsed, int expected) =>
        Assert.Equal(expected, LoadProfile.TargetVirtualUsersAt(Stages, elapsed));

    // 0 → 10/s in 10 s (50 users), 10/s for 20 s (200), down to 0 in 10 s (50).
    private static readonly LoadStage[] Arrivals = [new(10, 0, 10), new(20, 0, 10), new(10, 0, 0)];

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(5, 12.5)]
    [InlineData(10, 50)]
    [InlineData(20, 150)]
    [InlineData(35, 287.5)]
    [InlineData(100, 300)]
    public void Planned_arrivals_are_the_area_under_the_rate(double elapsed, double expected) =>
        Assert.Equal(expected, LoadProfile.ArrivalsUntil(Arrivals, elapsed), precision: 9);

    [Fact]
    public void Every_user_arrives_when_the_plan_reaches_it()
    {
        var times = LoadProfile.ArrivalTimes(Arrivals).ToArray();

        Assert.Equal(300, times.Length);
        Assert.Equal(times.Order(), times);
        Assert.InRange(times[^1], 39, 39.99);
        for (var n = 0; n < times.Length; n++)
        {
            Assert.Equal(n + 0.5, LoadProfile.ArrivalsUntil(Arrivals, times[n]), precision: 6);
        }

        // Evenly spaced while the rate is constant.
        Assert.All(times[50..249].Zip(times[51..250]), pair => Assert.Equal(0.1, pair.Second - pair.First, precision: 9));
    }

    [Fact]
    public void Stages_without_arrivals_or_duration_are_skipped()
    {
        Assert.Empty(LoadProfile.ArrivalTimes([new(10, 0, 0)]));
        Assert.Equal([12.5, 13.5], LoadProfile.ArrivalTimes([new(10, 0, 0), new(2, 0, 0), new(0, 0, 1), new(2, 0, 1)]));
    }
}
