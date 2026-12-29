using Breakpoint.Engine.Analysis;

namespace Breakpoint.Api.Data.Entities;

/// <summary>
/// One execution of a scenario (FR-05). <see cref="Status"/> changes only through
/// <c>RunStateMachine</c>; <see cref="ScenarioSnapshot"/> is what the agent ran, frozen at start (ADR-006).
/// </summary>
public sealed class Run
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required Guid ProjectId { get; init; }

    public Project Project { get; init; } = null!;

    /// <summary>Null once the scenario was deleted; the run keeps its name, origin and snapshot.</summary>
    public Guid? ScenarioId { get; set; }

    public required string ScenarioName { get; init; }

    public required string TargetOrigin { get; init; }

    /// <summary>JSON of the ScenarioDefinition, copied verbatim from the scenario at start.</summary>
    public required string ScenarioSnapshot { get; init; }

    public RunStatus Status { get; set; } = RunStatus.Queued;

    /// <summary>Set by a user, an admin or the kill switch; the agent learns it from its next metrics answer.</summary>
    public bool CancelRequested { get; set; }

    public RunTrigger Trigger { get; init; } = RunTrigger.Manual;

    /// <summary>Free text, e.g. a commit SHA from CI.</summary>
    public string? Label { get; init; }

    public Guid? StartedByUserId { get; init; }

    public Guid? AgentId { get; set; }

    /// <summary>How often the run was handed to an agent (the watchdog re-queues once).</summary>
    public int AssignAttempts { get; set; }

    public required DateTimeOffset QueuedAt { get; init; }

    public DateTimeOffset? AssignedAt { get; set; }

    public DateTimeOffset? StartedAt { get; set; }

    public DateTimeOffset? EndedAt { get; set; }

    /// <summary>Last accepted metrics batch: the watchdog's "agent is alive" signal.</summary>
    public DateTimeOffset? LastMetricsAt { get; set; }

    public required int PlannedDurationSeconds { get; init; }

    /// <summary>0 in the open model, which plans arrivals instead.</summary>
    public required int PeakVirtualUsers { get; init; }

    /// <summary>Open model only (ADR-051).</summary>
    public int? PeakArrivalsPerSecond { get; init; }

    public RunFailureReason? FailureReason { get; set; }

    /// <summary>Human-readable detail of a failure (from the agent or the watchdog).</summary>
    public string? Error { get; set; }

    /// <summary>The agent's CPU was saturated: its numbers are unreliable (§9.4).</summary>
    public bool AgentSaturated { get; set; }

    /// <summary>
    /// Set with the terminal status (FR-08 AC2): Passed/Failed only for a completed run, from its report;
    /// Inconclusive for every other end. Null while the run is active.
    /// </summary>
    public RunVerdict? Verdict { get; set; }

    /// <summary>The reference its scenario's later runs are compared with (FR-09, ADR-039). At most one per scenario.</summary>
    public bool IsBaseline { get; set; }

    /// <summary>
    /// When retention emptied the run's per-second histograms (ADR-047). From then on its stored summary can't be
    /// computed again, so nothing may drop or replace it.
    /// </summary>
    public DateTimeOffset? HistogramsPurgedAt { get; set; }

    public byte[] RowVersion { get; init; } = [];
}

public enum RunStatus
{
    Queued,
    Assigned,
    Running,
    Completed,
    Failed,
    Cancelled,
    TimedOut,
}

public enum RunTrigger
{
    Manual,
    CI,
}

public enum RunFailureReason
{
    /// <summary>Assigned twice, never acknowledged.</summary>
    AgentDidNotStart,

    /// <summary>No metrics for 15 s, or the agent restarted during the run.</summary>
    AgentLost,

    /// <summary>The agent reported a failure (blocked address, control plane unreachable, ...).</summary>
    AgentError,
}
