namespace Breakpoint.Api.Features.Runs;

/// <summary>Watchdog timings (FR-05 AC5), bound from the <c>Runs</c> section. Defaults are the specification's.</summary>
public sealed class RunOptions
{
    public const string Section = "Runs";

    /// <summary>Assigned but not acknowledged by the agent for this long → re-queue once, then fail.</summary>
    public int AssignTimeoutSeconds { get; set; } = 30;

    /// <summary>Running without a metrics batch for this long → Failed(AgentLost).</summary>
    public int MetricsTimeoutSeconds { get; set; } = 15;

    /// <summary>Running longer than planned + this → TimedOut.</summary>
    public int OverrunSeconds { get; set; } = 120;

    /// <summary>Queued for this long (no agent took it) → TimedOut.</summary>
    public int QueueTimeoutMinutes { get; set; } = 30;

    /// <summary>Per-second histograms of runs that ended longer ago than this are emptied (§7.2, ADR-047).</summary>
    public int HistogramRetentionDays { get; set; } = 30;

    public int WatchdogIntervalSeconds { get; set; } = 5;

    /// <summary>Tests switch the background loop off and sweep by hand with a test clock.</summary>
    public bool WatchdogEnabled { get; set; } = true;
}
