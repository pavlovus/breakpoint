namespace Breakpoint.Api.Data.Entities;

/// <summary>A registered load agent (FR-11). The secret is shown once; only its SHA-256 is stored.</summary>
public sealed class Agent
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required string Name { get; set; }

    public string? Region { get; set; }

    public required byte[] SecretHash { get; set; }

    public bool IsEnabled { get; set; } = true;

    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>Persisted occasionally (ADR-034); the live value is in memory.</summary>
    public DateTimeOffset? LastHeartbeatAt { get; set; }

    public string? Version { get; set; }
}
