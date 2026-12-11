namespace Breakpoint.Api.Data.Entities;

/// <summary>A user's workspace: owns targets, scenarios, runs and CI tokens (FR-02).</summary>
public sealed class Project
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required Guid OwnerId { get; init; }

    public required string Name { get; set; }

    public required DateTimeOffset CreatedAt { get; init; }
}
