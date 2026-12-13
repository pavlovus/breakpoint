using System.ComponentModel.DataAnnotations;
using Breakpoint.Api.Data;
using Breakpoint.Api.Data.Entities;
using Breakpoint.Api.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Breakpoint.Api.Features.Ci;

/// <summary>
/// The owner creates, lists and revokes the CI tokens of a project (FR-10 AC1). Everything goes through the owner
/// filter: another user's project or token is a 404.
/// </summary>
[ApiController]
public sealed class CiTokensController(AppDbContext db, ICurrentUser currentUser, TimeProvider clock) : ControllerBase
{
    /// <summary>A pipeline needs one or two; a long list of live tokens is only attack surface.</summary>
    public const int MaxActivePerProject = 20;

    private Guid UserId => currentUser.Id ?? throw new InvalidOperationException("Authenticated request without a user id.");

    [HttpGet("api/projects/{projectId:guid}/ci-tokens")]
    [ProducesResponseType<IReadOnlyList<CiTokenResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<CiTokenResponse>>> List(Guid projectId, CancellationToken cancellationToken)
    {
        if (!await db.Projects.AnyAsync(p => p.Id == projectId, cancellationToken))
        {
            return NotFound();
        }

        var tokens = await db.CiTokens.AsNoTracking()
            .Where(t => t.ProjectId == projectId)
            .OrderByDescending(t => t.CreatedAt)
            .ToListAsync(cancellationToken);
        return tokens.ConvertAll(ToResponse);
    }

    /// <summary>The token is in this answer only, never again.</summary>
    [HttpPost("api/projects/{projectId:guid}/ci-tokens")]
    [ProducesResponseType<CiTokenCreatedResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<CiTokenCreatedResponse>> Create(Guid projectId, CreateCiTokenRequest request, CancellationToken cancellationToken)
    {
        if (!await db.Projects.AnyAsync(p => p.Id == projectId, cancellationToken))
        {
            return NotFound();
        }

        if (await db.CiTokens.CountAsync(t => t.ProjectId == projectId && t.RevokedAt == null, cancellationToken) >= MaxActivePerProject)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: $"A project can have at most {MaxActivePerProject} active CI tokens. Revoke one first.");
        }

        var (value, prefix) = CiTokenSecrets.Generate();
        var now = clock.GetUtcNow();
        var token = new CiToken
        {
            ProjectId = projectId,
            Name = request.Name.Trim(),
            Prefix = prefix,
            SecretHash = CiTokenSecrets.Hash(value),
            CreatedAt = now,
        };
        db.CiTokens.Add(token);
        AuditLog.Add(db, now, UserId, "citoken.create", nameof(CiToken), token.Id, new { projectId, token.Name, token.Prefix });
        await db.SaveChangesAsync(cancellationToken);
        return Created($"/api/projects/{projectId}/ci-tokens", new CiTokenCreatedResponse(ToResponse(token), value));
    }

    /// <summary>Takes effect on the token's next call. Revoking twice is fine (204 again).</summary>
    [HttpDelete("api/ci-tokens/{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Revoke(Guid id, CancellationToken cancellationToken)
    {
        var token = await db.CiTokens.SingleOrDefaultAsync(t => t.Id == id, cancellationToken);
        if (token is null)
        {
            return NotFound();
        }

        if (token.RevokedAt is null)
        {
            var now = clock.GetUtcNow();
            token.RevokedAt = now;
            AuditLog.Add(db, now, UserId, "citoken.revoke", nameof(CiToken), token.Id, new { token.ProjectId, token.Name, token.Prefix });
            await db.SaveChangesAsync(cancellationToken);
        }

        return NoContent();
    }

    private static CiTokenResponse ToResponse(CiToken token) =>
        new(token.Id, token.ProjectId, token.Name, token.Prefix, token.CreatedAt, token.LastUsedAt, token.RevokedAt);
}

public sealed record CreateCiTokenRequest([Required, MinLength(1), MaxLength(100)] string Name);

public sealed record CiTokenResponse(
    Guid Id, Guid ProjectId, string Name, string Prefix, DateTimeOffset CreatedAt, DateTimeOffset? LastUsedAt, DateTimeOffset? RevokedAt);

/// <summary>Shown once. <see cref="Token"/> goes into a secret pipeline variable.</summary>
public sealed record CiTokenCreatedResponse(CiTokenResponse CiToken, string Token);
