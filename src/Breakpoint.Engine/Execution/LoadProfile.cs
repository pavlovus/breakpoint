using Breakpoint.Contracts.Scenarios;

namespace Breakpoint.Engine.Execution;

/// <summary>
/// The ramp math of FR-04 AC1: each stage moves linearly from the previous level (0 at the start) to its
/// target. Same shape as the SPA's preview (<c>web/src/scenarios/loadProfile.ts</c>), so the chart shows
/// exactly what the agent runs.
/// </summary>
public static class LoadProfile
{
    /// <summary>Planned virtual users at <paramref name="elapsedSeconds"/>; 0 before the start and after the end.</summary>
    public static double VirtualUsersAt(IReadOnlyList<LoadStage> stages, double elapsedSeconds)
    {
        ArgumentNullException.ThrowIfNull(stages);
        if (elapsedSeconds < 0)
        {
            return 0;
        }

        double previous = 0;
        var remaining = elapsedSeconds;
        foreach (var stage in stages)
        {
            if (stage.DurationSeconds <= 0)
            {
                previous = stage.TargetVirtualUsers;
                continue;
            }

            if (remaining <= stage.DurationSeconds)
            {
                return previous + ((stage.TargetVirtualUsers - previous) * (remaining / stage.DurationSeconds));
            }

            remaining -= stage.DurationSeconds;
            previous = stage.TargetVirtualUsers;
        }

        return 0;
    }

    /// <summary>Whole virtual users the scheduler should run (nearest integer, never negative).</summary>
    public static int TargetVirtualUsersAt(IReadOnlyList<LoadStage> stages, double elapsedSeconds) =>
        Math.Max(0, (int)Math.Round(VirtualUsersAt(stages, elapsedSeconds), MidpointRounding.AwayFromZero));

    /// <summary>Open model: how many users should have arrived by <paramref name="elapsedSeconds"/> (the area under the rate).</summary>
    public static double ArrivalsUntil(IReadOnlyList<LoadStage> stages, double elapsedSeconds)
    {
        ArgumentNullException.ThrowIfNull(stages);
        double arrivals = 0, rate = 0;
        var remaining = Math.Max(0, elapsedSeconds);
        foreach (var stage in stages)
        {
            var time = Math.Min(remaining, stage.DurationSeconds);
            if (stage.DurationSeconds > 0)
            {
                arrivals += (rate * time) + ((stage.TargetArrivalsPerSecond - rate) / stage.DurationSeconds * time * time / 2);
            }

            rate = stage.TargetArrivalsPerSecond;
            remaining -= time;
        }

        return arrivals;
    }

    /// <summary>
    /// Open model: when each user arrives, in seconds since the start. User n arrives when <see cref="ArrivalsUntil"/>
    /// reaches n − 0.5: evenly spaced at a constant rate, and never exactly at the end, where it could not finish.
    /// </summary>
    public static IEnumerable<double> ArrivalTimes(IReadOnlyList<LoadStage> stages)
    {
        ArgumentNullException.ThrowIfNull(stages);
        double stageStart = 0, arrivedBefore = 0, rate = 0;
        var next = 0.5;
        foreach (var stage in stages)
        {
            if (stage.DurationSeconds <= 0)
            {
                rate = stage.TargetArrivalsPerSecond;
                continue;
            }

            var slope = (stage.TargetArrivalsPerSecond - rate) / stage.DurationSeconds;
            var inStage = (rate + stage.TargetArrivalsPerSecond) / 2 * stage.DurationSeconds;
            for (; next < arrivedBefore + inStage; next++)
            {
                // Solves rate·t + slope·t²/2 = arrivals for t, in the form that also works for a slope of 0.
                var arrivals = next - arrivedBefore;
                var root = Math.Sqrt(Math.Max(0, (rate * rate) + (2 * slope * arrivals)));
                yield return stageStart + Math.Min(2 * arrivals / (rate + root), stage.DurationSeconds);
            }

            stageStart += stage.DurationSeconds;
            arrivedBefore += inStage;
            rate = stage.TargetArrivalsPerSecond;
        }
    }
}
