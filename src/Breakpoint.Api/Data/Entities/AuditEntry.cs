namespace Breakpoint.Api.Data.Entities;

/// <summary>Append-only record of security-relevant actions (FR-05 AC7, FR-12 AC5, §17).</summary>
public sealed class AuditEntry
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required DateTimeOffset At { get; init; }

    /// <summary>Null for the system (watchdog) and for agents.</summary>
    public Guid? UserId { get; init; }

    /// <summary>e.g. <c>run.start</c>, <c>run.cancel</c>, <c>killswitch.set</c>, <c>agent.rotate</c>.</summary>
    public required string Action { get; init; }

    public required string EntityType { get; init; }

    public required string EntityId { get; init; }

    /// <summary>JSON object. Never secrets or target headers.</summary>
    public required string Details { get; init; }
}
