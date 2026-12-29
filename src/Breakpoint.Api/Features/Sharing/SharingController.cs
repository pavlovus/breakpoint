using System.Security.Claims;
using System.Text.Json;
using Breakpoint.Api.Data;
using Breakpoint.Api.Data.Entities;
using Breakpoint.Api.Features.Reports;
using Breakpoint.Api.Features.Runs;
using Breakpoint.Api.Features.Scenarios;
using Breakpoint.Api.Infrastructure;
using Breakpoint.Contracts.Scenarios;
using Breakpoint.Engine.Analysis;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Breakpoint.Api.Features.Sharing;

/// <summary>
/// Share links (FR-08 AC5, F-15, ADR-041). The owner endpoints find the run through the owner filter (someone
/// else's run is a 404); the public one resolves the run from the token alone.
/// </summary>
[ApiController]
public sealed class SharingController(AppDbContext db, RunReports reports, TimeProvider clock) : ControllerBase
{
    /// <summary>Creates a link, replacing the active one. The token is in this answer only.</summary>
    [HttpPost("api/runs/{id:guid}/share")]
    [ProducesResponseType<ShareLinkCreatedResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ShareLinkCreatedResponse>> Create(Guid id, CancellationToken cancellationToken)
    {
        var status = await db.Runs.Where(r => r.Id == id).Select(r => (RunStatus?)r.Status).SingleOrDefaultAsync(cancellationToken);
        if (status is null)
        {
            return NotFound();
        }

        if (!RunStateMachine.IsTerminal(status.Value))
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: "Only an ended run can be shared: its report doesn't exist yet.");
        }

        var userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var token = ShareTokens.Generate();
        var link = new ShareLink { RunId = id, TokenHash = ShareTokens.Hash(token), CreatedAt = clock.GetUtcNow() };
        try
        {
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
                var revoked = await db.ShareLinks.Where(l => l.RunId == id && l.RevokedAt == null)
                    .ExecuteUpdateAsync(l => l.SetProperty(x => x.RevokedAt, link.CreatedAt), cancellationToken);
                db.ShareLinks.Add(link);
                AuditLog.Add(db, link.CreatedAt, userId, "run.share", nameof(Run), id, new { shareLinkId = link.Id, replacedActiveLink = revoked > 0 });
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            });
        }
        catch (Exception e) when (e is DbUpdateException or SqlException { Number: 2601 or 2627 })
        {
            // Two links created for the same run at once: the filtered unique index let one of them win.
            return Problem(statusCode: StatusCodes.Status409Conflict, title: "Another link was just created for this run. Reload and try again.");
        }

        return Created((string?)null, new ShareLinkCreatedResponse(token, $"{Request.Scheme}://{Request.Host}/r/{token}", link.CreatedAt));
    }

    /// <summary>Whether the run has an active link (the token itself can't be shown again).</summary>
    [HttpGet("api/runs/{id:guid}/share")]
    [ProducesResponseType<ShareLinkResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ShareLinkResponse>> Get(Guid id, CancellationToken cancellationToken)
    {
        var createdAt = await db.ShareLinks.Where(l => l.RunId == id && l.RevokedAt == null)
            .Select(l => (DateTimeOffset?)l.CreatedAt)
            .SingleOrDefaultAsync(cancellationToken);
        return createdAt is { } at ? new ShareLinkResponse(at) : NotFound();
    }

    /// <summary>Revokes the active link; the link stops working at once. Idempotent.</summary>
    [HttpDelete("api/runs/{id:guid}/share")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Revoke(Guid id, CancellationToken cancellationToken)
    {
        if (!await db.Runs.AnyAsync(r => r.Id == id, cancellationToken))
        {
            return NotFound();
        }

        var now = clock.GetUtcNow();
        var revoked = await db.ShareLinks.Where(l => l.RunId == id && l.RevokedAt == null)
            .ExecuteUpdateAsync(l => l.SetProperty(x => x.RevokedAt, now), cancellationToken);
        if (revoked > 0)
        {
            AuditLog.Add(db, now, Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!), "run.unshare", nameof(Run), id, new { });
            await db.SaveChangesAsync(cancellationToken);
        }

        return NoContent();
    }

    /// <summary>
    /// The public, read-only view (US-8). Unknown, malformed and revoked tokens get the same 404. The answer is an
    /// allow-list: nothing from the scenario but its name and thresholds, no error text, no ids but the run's.
    /// </summary>
    [HttpGet("api/shared/{token}")]
    [AllowAnonymous]
    [EnableRateLimiting(SharingServiceCollectionExtensions.SharedRateLimitPolicy)]
    [ProducesResponseType<SharedRunResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<SharedRunResponse>> GetShared(string token, CancellationToken cancellationToken)
    {
        // A link can be revoked at any moment, so no cache may keep the report.
        Response.Headers.CacheControl = "no-store";
        if (!ShareTokens.TryHash(token, out var hash))
        {
            return NotFound();
        }

        var runId = await db.ShareLinks.IgnoreQueryFilters([AppDbContext.OwnerFilter])
            .Where(l => l.TokenHash == hash && l.RevokedAt == null)
            .Select(l => (Guid?)l.RunId)
            .SingleOrDefaultAsync(cancellationToken);
        var run = runId is { } found
            ? await db.Runs.IgnoreQueryFilters([AppDbContext.OwnerFilter]).SingleOrDefaultAsync(r => r.Id == found, cancellationToken)
            : null;
        if (run is null || !RunStateMachine.IsTerminal(run.Status))
        {
            return NotFound();
        }

        var report = await reports.GetAsync(run, cancellationToken);
        var series = await RunsController.LoadSeriesAsync(db.RunSeconds.IgnoreQueryFilters([AppDbContext.OwnerFilter]), run.Id, RunSecond.AllSteps, cancellationToken);
        var thresholds = JsonSerializer.Deserialize<ScenarioDefinition>(run.ScenarioSnapshot, ScenariosController.DefinitionJson)!.Thresholds;
        return new SharedRunResponse(
            run.ScenarioName,
            run.TargetOrigin,
            run.Label,
            run.Status,
            run.Verdict,
            run.QueuedAt,
            run.StartedAt,
            run.EndedAt,
            run.PlannedDurationSeconds,
            run.PeakVirtualUsers,
            run.PeakArrivalsPerSecond,
            thresholds,
            report,
            series);
    }
}

public sealed record ShareLinkCreatedResponse(string Token, string Url, DateTimeOffset CreatedAt);

public sealed record ShareLinkResponse(DateTimeOffset CreatedAt);

public sealed record SharedRunResponse(
    string ScenarioName,
    string TargetOrigin,
    string? Label,
    RunStatus Status,
    RunVerdict? Verdict,
    DateTimeOffset QueuedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? EndedAt,
    int PlannedDurationSeconds,
    int PeakVirtualUsers,
    int? PeakArrivalsPerSecond,
    ScenarioThresholds? Thresholds,
    RunReport Report,
    IReadOnlyList<RunPoint> Series);
