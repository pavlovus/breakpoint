namespace Breakpoint.Contracts;

/// <summary>
/// Hard caps (FR-12 AC1, ADR-026), enforced by the control plane when a scenario is saved or a run
/// starts, and again by the agent. Bound from the <c>Safety</c> configuration section.
/// </summary>
public sealed record SafetyLimits
{
    public const string Section = "Safety";

    public static readonly SafetyLimits Default = new();

    public int MaxVirtualUsers { get; init; } = 200;

    public int MaxRequestsPerSecond { get; init; } = 300;

    public int MaxDurationSeconds { get; init; } = 600;

    /// <summary>Run starts per user in a rolling 24 h (checked by the control plane only).</summary>
    public int MaxRunsPerUserPerDay { get; init; } = 20;
}
