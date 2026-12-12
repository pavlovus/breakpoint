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
}
