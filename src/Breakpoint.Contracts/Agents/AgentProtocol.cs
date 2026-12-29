using Breakpoint.Contracts.Scenarios;

namespace Breakpoint.Contracts.Agents;

// Agent ↔ control plane protocol (§8.2 "Agent API", ADR-020). The agent pulls; the control plane never
// calls the agent. Every request carries "Authorization: Agent <agentId>.<secret>".

/// <summary>Header scheme of agent requests.</summary>
public static class AgentAuth
{
    public const string Scheme = "Agent";
}

/// <summary><c>POST /api/agent/heartbeat</c>, every ~10 s (FR-11 AC3).</summary>
public sealed record HeartbeatRequest(string Version, double CpuPercent, long MemoryMb, int OpenSockets, Guid? CurrentRunId);

/// <summary>
/// Answer of <c>POST /api/agent/jobs/next</c>: what to run, where, and the caps to enforce. The scenario is
/// the run's immutable snapshot (ADR-006), the origin the verified target.
/// </summary>
public sealed record AgentJob(Guid RunId, string Origin, ScenarioDefinition Scenario, SafetyLimits Caps);

/// <summary>
/// <c>POST /api/agent/runs/{id}/metrics</c> body (FR-06 AC6). <see cref="Sequence"/> starts at 0 and only
/// increases after a batch was accepted, so a retry repeats the same number and the same data (idempotent).
/// </summary>
public sealed record MetricsBatch(long Sequence, IReadOnlyList<StepSecond> Seconds, double CpuPercent);

/// <summary>
/// One step during one second of the run. Counts are per outcome (FR-06 AC4); <see cref="Requests"/> is their
/// sum. <see cref="Histogram"/> is an encoded <c>LatencyHistogram</c> (µs) of every request that got an
/// answer or timed out: all requests except connection errors.
/// </summary>
public sealed record StepSecond
{
    /// <summary>0-based second since the agent started the run.</summary>
    public int Second { get; init; }

    public int StepIndex { get; init; }

    /// <summary>Virtual users running at the end of the second (same value on every step of the second).</summary>
    public int ActiveVirtualUsers { get; init; }

    public int Requests { get; init; }

    public int Successes { get; init; }

    public int HttpErrors { get; init; }

    public int Timeouts { get; init; }

    public int ConnectionErrors { get; init; }

    /// <summary>Answered with the expected status, but the body hit the 1 MB read cap (FR-06 AC3).</summary>
    public int BodyTooLarge { get; init; }

    /// <summary>Answered with the expected status, but without a value the step has to extract (F-16).</summary>
    public int ExtractionErrors { get; init; }

    /// <summary>Status code → count, for every response received.</summary>
    public IReadOnlyDictionary<int, int> StatusCodes { get; init; } = new Dictionary<int, int>();

    /// <summary>Base64 in JSON.</summary>
    public byte[] Histogram { get; init; } = [];
}

/// <summary>Answer to started/metrics: <c>false</c> = stop now (cancel, kill switch, run ended on the server).</summary>
public sealed record ContinueResponse(bool Continue);

public enum RunEndReason
{
    Completed,
    Cancelled,
    Failed,
}

/// <summary>
/// <c>POST /api/agent/runs/{id}/finished</c>. <see cref="AgentSaturated"/>: the agent's CPU was above 85 % for
/// 5 s or more, so its numbers are unreliable (§9.4).
/// </summary>
public sealed record RunFinishedRequest(RunEndReason Reason, string? Error, bool AgentSaturated);
