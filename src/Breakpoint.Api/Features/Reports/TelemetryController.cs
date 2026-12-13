using Breakpoint.Api.Data;
using Breakpoint.Api.Features.Targets;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Breakpoint.Api.Features.Reports;

/// <summary>
/// "Open target telemetry" (FR-08 AC6, F-14). Kept out of <see cref="RunReport"/> so a shared report
/// never reveals the target's subscription (ADR-040).
/// </summary>
[ApiController]
public sealed class TelemetryController(AppDbContext db, TimeProvider clock) : ControllerBase
{
    /// <summary>Requests that were in flight when the window opened or closed still land inside it.</summary>
    private static readonly TimeSpan Margin = TimeSpan.FromMinutes(1);

    [HttpGet("api/runs/{id:guid}/telemetry")]
    [ProducesResponseType<TelemetryLinkResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<TelemetryLinkResponse>> Get(Guid id, CancellationToken cancellationToken)
    {
        var run = await db.Runs.AsNoTracking()
            .Where(r => r.Id == id)
            .Select(r => new { r.ProjectId, r.TargetOrigin, r.StartedAt, r.EndedAt })
            .SingleOrDefaultAsync(cancellationToken);
        if (run is null)
        {
            return NotFound();
        }

        // A run that never started sent no traffic: there is nothing to look at.
        if (run.StartedAt is not { } startedAt)
        {
            return new TelemetryLinkResponse(null);
        }

        // The run keeps the origin, not the target id; (ProjectId, Origin) is unique. A deleted target means no link.
        var resourceId = await db.Targets.AsNoTracking()
            .Where(t => t.ProjectId == run.ProjectId && t.Origin == run.TargetOrigin)
            .Select(t => t.AppInsightsResourceId)
            .SingleOrDefaultAsync(cancellationToken);
        if (resourceId is null)
        {
            return new TelemetryLinkResponse(null);
        }

        var end = run.EndedAt ?? clock.GetUtcNow();
        return new TelemetryLinkResponse(AppInsights.BuildLogsLink(resourceId, startedAt - Margin, end + Margin));
    }
}

public sealed record TelemetryLinkResponse(string? Url);
