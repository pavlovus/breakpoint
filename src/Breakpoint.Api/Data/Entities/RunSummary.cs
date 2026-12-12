namespace Breakpoint.Api.Data.Entities;

/// <summary>
/// The computed report of an ended run (FR-08 AC1), stored as JSON. A cache of what the run's
/// <see cref="RunSecond"/> rows say (ADR-035): missing or outdated → computed again from them.
/// </summary>
public sealed class RunSummary
{
    public required Guid RunId { get; init; }

    public Run Run { get; init; } = null!;

    /// <summary>Layout of <see cref="Summary"/>; a summary of another version is recomputed when read.</summary>
    public required int FormatVersion { get; set; }

    public required DateTimeOffset ComputedAt { get; set; }

    public required string Summary { get; set; }
}
