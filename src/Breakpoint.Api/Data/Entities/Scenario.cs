namespace Breakpoint.Api.Data.Entities;

/// <summary>A saved load test against one target (FR-04). <see cref="Definition"/> is the JSON of a ScenarioDefinition.</summary>
public sealed class Scenario
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required Guid ProjectId { get; init; }

    public Project Project { get; init; } = null!;

    public required Guid TargetId { get; set; }

    public Target Target { get; init; } = null!;

    public required string Name { get; set; }

    /// <summary>Stored as JSON, not as tables: it is always read and written whole, and runs copy it verbatim.</summary>
    public required string Definition { get; set; }

    /// <summary>Visible edit counter; the client sends it back on update (lost-update check).</summary>
    public int Version { get; set; } = 1;

    /// <summary>SQL Server rowversion: catches two updates racing between read and write.</summary>
    public byte[] RowVersion { get; init; } = [];

    public required DateTimeOffset CreatedAt { get; init; }

    public required DateTimeOffset UpdatedAt { get; set; }
}
