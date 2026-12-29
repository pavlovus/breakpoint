using System.Buffers.Text;
using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using Breakpoint.Api.Data;
using Breakpoint.Api.Data.Entities;
using Breakpoint.Api.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Breakpoint.Api.Features.Targets;

[ApiController]
public sealed class TargetsController(
    AppDbContext db, TargetVerifier verifier, IOptions<TargetOptions> options, IOptions<Quotas> quotas, TimeProvider clock) : ControllerBase
{
    public const string VerifyRateLimitPolicy = "verify";

    [HttpGet("api/projects/{projectId:guid}/targets")]
    [ProducesResponseType<IReadOnlyList<TargetResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<TargetResponse>>> List(Guid projectId, CancellationToken cancellationToken)
    {
        if (!await db.Projects.AnyAsync(p => p.Id == projectId, cancellationToken))
        {
            return NotFound();
        }

        var targets = await db.Targets.AsNoTracking()
            .Where(t => t.ProjectId == projectId)
            .OrderBy(t => t.Origin)
            .ToListAsync(cancellationToken);
        return targets.ConvertAll(ToResponse);
    }

    [HttpPost("api/projects/{projectId:guid}/targets")]
    [ProducesResponseType<TargetResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<TargetResponse>> Create(Guid projectId, CreateTargetRequest request, CancellationToken cancellationToken)
    {
        // Write-path ownership check: the project must be visible through the owner filter.
        if (!await db.Projects.AnyAsync(p => p.Id == projectId, cancellationToken))
        {
            return NotFound();
        }

        if (!TargetOrigin.TryParse(request.Origin, options.Value, out var origin, out var error))
        {
            ModelState.AddModelError("origin", error);
            return ValidationProblem(ModelState);
        }

        if (await db.Targets.AnyAsync(t => t.ProjectId == projectId && t.Origin == origin, cancellationToken))
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: $"{origin} is already a target of this project.");
        }

        if (await db.Targets.CountAsync(t => t.ProjectId == projectId, cancellationToken) >= quotas.Value.MaxTargetsPerProject)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: $"A project can have at most {quotas.Value.MaxTargetsPerProject} targets. Delete one first.");
        }

        var target = new Target
        {
            ProjectId = projectId,
            Origin = origin,
            // 256 random bits (FR-03 AC3 asks for ≥ 128); the prefix makes the file self-describing.
            VerificationToken = "bpv_" + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32)),
            CreatedAt = clock.GetUtcNow(),
        };
        db.Targets.Add(target);
        await db.SaveChangesAsync(cancellationToken);
        return CreatedAtAction(nameof(Get), new { id = target.Id }, ToResponse(target));
    }

    [HttpGet("api/targets/{id:guid}")]
    [ProducesResponseType<TargetResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<TargetResponse>> Get(Guid id, CancellationToken cancellationToken)
    {
        var target = await db.Targets.AsNoTracking().SingleOrDefaultAsync(t => t.Id == id, cancellationToken);
        return target is null ? NotFound() : ToResponse(target);
    }

    /// <summary>
    /// "Verify now" (FR-03 AC3). Always answers 200 with the updated target; a failed attempt clears an
    /// earlier verification (ownership may have changed) and carries the reason in <c>lastVerificationError</c>.
    /// Without a body, or without a method in it, the target keeps its method.
    /// </summary>
    [HttpPost("api/targets/{id:guid}/verify")]
    [EnableRateLimiting(VerifyRateLimitPolicy)]
    [ProducesResponseType<TargetResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<TargetResponse>> Verify(
        Guid id, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] VerifyTargetRequest? request, CancellationToken cancellationToken)
    {
        var target = await db.Targets.SingleOrDefaultAsync(t => t.Id == id, cancellationToken);
        if (target is null)
        {
            return NotFound();
        }

        target.VerificationMethod = request?.Method ?? target.VerificationMethod;
        var result = await verifier.VerifyAsync(target.Origin, target.VerificationToken, target.VerificationMethod, cancellationToken);
        var now = clock.GetUtcNow();
        target.LastVerificationAttemptAt = now;
        target.LastVerificationError = result.Error;
        target.VerifiedAt = result.Success ? now : null;
        target.VerificationExpiresAt = result.Success ? now.AddDays(options.Value.VerificationValidityDays) : null;
        await db.SaveChangesAsync(cancellationToken);
        return ToResponse(target);
    }

    /// <summary>Sets or clears (null/blank) the target's App Insights component (F-14).</summary>
    [HttpPut("api/targets/{id:guid}/app-insights")]
    [ProducesResponseType<TargetResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<TargetResponse>> SetAppInsights(Guid id, SetAppInsightsRequest request, CancellationToken cancellationToken)
    {
        var target = await db.Targets.SingleOrDefaultAsync(t => t.Id == id, cancellationToken);
        if (target is null)
        {
            return NotFound();
        }

        if (!AppInsights.TryParseResourceId(request.ResourceId, out var resourceId, out var error))
        {
            ModelState.AddModelError("resourceId", error);
            return ValidationProblem(ModelState);
        }

        target.AppInsightsResourceId = resourceId;
        await db.SaveChangesAsync(cancellationToken);
        return ToResponse(target);
    }

    [HttpDelete("api/targets/{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        var scenarios = await db.Scenarios.CountAsync(s => s.TargetId == id, cancellationToken);
        if (scenarios > 0)
        {
            return Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: $"This target is used by {scenarios} scenario(s). Delete or move them first.");
        }

        var deleted = await db.Targets.Where(t => t.Id == id).ExecuteDeleteAsync(cancellationToken);
        return deleted == 0 ? NotFound() : NoContent();
    }

    private TargetResponse ToResponse(Target target)
    {
        var now = clock.GetUtcNow();
        var status = target.VerifiedAt is null ? TargetStatus.Unverified
            : target.VerificationExpiresAt <= now ? TargetStatus.Expired
            : TargetStatus.Verified;
        return new TargetResponse(
            target.Id,
            target.ProjectId,
            target.Origin,
            status,
            target.VerifiedAt,
            target.VerificationExpiresAt,
            target.LastVerificationAttemptAt,
            target.LastVerificationError,
            new VerificationInstructions(target.VerificationMethod, target.Origin + TargetVerifier.FilePath, target.VerificationToken, TargetVerifier.DnsName(target.Origin)),
            target.AppInsightsResourceId);
    }
}

public sealed record CreateTargetRequest([Required, MaxLength(300)] string Origin);

public sealed record SetAppInsightsRequest([MaxLength(AppInsights.MaxResourceIdLength)] string? ResourceId);

public enum TargetStatus
{
    Unverified,
    Verified,
    Expired,
}

public sealed record VerifyTargetRequest([EnumDataType(typeof(VerificationMethod))] VerificationMethod? Method);

/// <summary>
/// What to publish where (FR-03 AC7). The file, or the TXT record <see cref="DnsName"/> (null: not possible for this
/// target), must contain <see cref="FileContent"/>. <see cref="Method"/>: the one used last.
/// </summary>
public sealed record VerificationInstructions(VerificationMethod Method, string FileUrl, string FileContent, string? DnsName);

public sealed record TargetResponse(
    Guid Id,
    Guid ProjectId,
    string Origin,
    TargetStatus Status,
    DateTimeOffset? VerifiedAt,
    DateTimeOffset? VerificationExpiresAt,
    DateTimeOffset? LastVerificationAttemptAt,
    string? LastVerificationError,
    VerificationInstructions Verification,
    string? AppInsightsResourceId);
