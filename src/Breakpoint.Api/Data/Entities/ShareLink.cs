namespace Breakpoint.Api.Data.Entities;

/// <summary>A read-only public link to an ended run's report (F-15, ADR-041). Only the token's hash is stored.</summary>
public sealed class ShareLink
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required Guid RunId { get; init; }

    /// <summary>Navigation used by the owner query filter.</summary>
    public Run Run { get; init; } = null!;

    /// <summary>SHA-256 of the whole token: the token itself has 256 random bits, so no salt or slow hash is needed.</summary>
    public required byte[] TokenHash { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>Revoked links keep their row for the audit trail; the filtered unique index ignores them.</summary>
    public DateTimeOffset? RevokedAt { get; set; }
}
