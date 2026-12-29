namespace Breakpoint.Api.Data.Entities;

/// <summary>An origin (scheme + host + port) the owner proved they control (FR-03).</summary>
public sealed class Target
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required Guid ProjectId { get; init; }

    /// <summary>Navigation used by the owner query filter.</summary>
    public Project Project { get; init; } = null!;

    /// <summary>Canonical form, e.g. <c>https://app-slowshop-pv7002.azurewebsites.net</c>.</summary>
    public required string Origin { get; init; }

    /// <summary>Not a secret (it gets published on the target), but random so nobody else can claim the origin.</summary>
    public required string VerificationToken { get; init; }

    /// <summary>What the owner chose last; the re-check before every run uses it too.</summary>
    public VerificationMethod VerificationMethod { get; set; } = VerificationMethod.HttpFile;

    public DateTimeOffset? VerifiedAt { get; set; }

    public DateTimeOffset? VerificationExpiresAt { get; set; }

    public DateTimeOffset? LastVerificationAttemptAt { get; set; }

    /// <summary>Human-readable reason of the last failed attempt, shown in the UI (FR-03 AC7).</summary>
    public string? LastVerificationError { get; set; }

    /// <summary>
    /// ARM id of the target's own App Insights component (F-14). An id, not a URL: the server builds the
    /// portal link itself, so a report can never carry a link the user typed (ADR-040).
    /// </summary>
    public string? AppInsightsResourceId { get; set; }

    public required DateTimeOffset CreatedAt { get; init; }
}

public enum VerificationMethod
{
    HttpFile,

    /// <summary>A DNS TXT record plus a valid certificate on the origin (F-17, ADR-052).</summary>
    DnsTxt,
}
