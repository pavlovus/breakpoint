using Breakpoint.Api.Data;
using Breakpoint.Api.Data.Entities;
using Breakpoint.Api.Features.Runs;
using Breakpoint.Engine.Analysis;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Breakpoint.Api.Features.Reports;

/// <summary>The report of an ended run (FR-08). The run is looked up through the owner filter: someone else's is a 404.</summary>
[ApiController]
public sealed class ReportsController(AppDbContext db, RunReports reports) : ControllerBase
{
    public const int TrendRuns = 50;

    [HttpGet("api/runs/{id:guid}/report")]
    [ProducesResponseType<RunReport>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<RunReport>> Get(Guid id, CancellationToken cancellationToken)
    {
        var run = await db.Runs.SingleOrDefaultAsync(r => r.Id == id, cancellationToken);
        if (run is null)
        {
            return NotFound();
        }

        if (!RunStateMachine.IsTerminal(run.Status))
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: "The run has not ended yet; the live view shows its numbers so far.");
        }

        return await reports.GetAsync(run, cancellationToken);
    }

    /// <summary>F-21: how the scenario's results moved, its last <see cref="TrendRuns"/> completed runs, oldest first.</summary>
    [HttpGet("api/scenarios/{id:guid}/trend")]
    [ProducesResponseType<IReadOnlyList<TrendPoint>>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<TrendPoint>>> Trend(Guid id, CancellationToken cancellationToken)
    {
        if (!await db.Scenarios.AnyAsync(s => s.Id == id, cancellationToken))
        {
            return NotFound();
        }

        // Without the snapshots: they are large and not needed here. Runs that ended early would only add noise.
        var runs = await db.Runs
            .Where(r => r.ScenarioId == id && r.Status == RunStatus.Completed)
            .OrderByDescending(r => r.QueuedAt)
            .Take(TrendRuns)
            .Select(r => new
            {
                r.Id, r.Label, r.QueuedAt, r.Verdict, r.IsBaseline, r.AgentSaturated, r.PeakVirtualUsers, r.PeakArrivalsPerSecond,
                Summary = db.RunSummaries.Where(s => s.RunId == r.Id).Select(s => s.Summary).FirstOrDefault(),
            })
            .ToListAsync(cancellationToken);

        var points = new List<TrendPoint>(runs.Count);
        foreach (var run in Enumerable.Reverse(runs))
        {
            // Missing only after late metrics dropped it. The totals mean the same in every format version.
            var overall = run.Summary is { } stored
                ? RunReports.Read(stored).Overall
                : (await reports.GetAsync(await db.Runs.SingleAsync(r => r.Id == run.Id, cancellationToken), cancellationToken)).Summary.Overall;
            points.Add(new TrendPoint(
                run.Id, run.Label, run.QueuedAt, run.Verdict, run.IsBaseline, run.AgentSaturated, run.PeakVirtualUsers, run.PeakArrivalsPerSecond,
                overall.P95Ms, overall.AverageRequestsPerSecond, overall.ErrorRatePercent));
        }

        return points;
    }
}

public sealed record TrendPoint(
    Guid RunId, string? Label, DateTimeOffset QueuedAt, RunVerdict? Verdict, bool IsBaseline, bool AgentSaturated,
    int PeakVirtualUsers, int? PeakArrivalsPerSecond, double P95Ms, double RequestsPerSecond, double ErrorRatePercent);
