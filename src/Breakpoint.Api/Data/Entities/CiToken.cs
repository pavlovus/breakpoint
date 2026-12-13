namespace Breakpoint.Api.Data.Entities;

/// <summary>
/// A token a pipeline uses to start and read runs of one project (FR-10 AC1, ADR-037). The token is shown once;
/// only its SHA-256 is stored, found by <see cref="Prefix"/>. Revoking keeps the row for the list and the audit trail.
/// </summary>
public sealed class CiToken
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required Guid ProjectId { get; init; }

    /// <summary>Navigation used by the owner query filter.</summary>
    public Project Project { get; init; } = null!;

    /// <summary>What the owner calls it, e.g. "Azure DevOps main pipeline".</summary>
    public required string Name { get; init; }

    /// <summary>The 12 hex characters after <c>bp_</c>: not secret, unique, the lookup key (and how the UI tells tokens apart).</summary>
    public required string Prefix { get; init; }

    public required byte[] SecretHash { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>Updated at most once a minute (ADR-037).</summary>
    public DateTimeOffset? LastUsedAt { get; set; }

    public DateTimeOffset? RevokedAt { get; set; }
}
