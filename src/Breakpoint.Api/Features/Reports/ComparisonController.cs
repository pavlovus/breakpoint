using System.Security.Claims;
using Breakpoint.Api.Data;
using Breakpoint.Api.Data.Entities;
using Breakpoint.Api.Features.Runs;
using Breakpoint.Api.Infrastructure;
using Breakpoint.Engine.Analysis;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Breakpoint.Api.Features.Reports;

/// <summary>
/// Baselines and comparisons (FR-09, ADR-039). Every run is looked up through the owner filter: another user's run
/// is a 404, whichever side of a comparison it is on.
/// </summary>
[ApiController]
public sealed class ComparisonController(AppDbContext db, RunReports reports, TimeProvider clock) : ControllerBase
{
    /// <summary>Makes this completed run its scenario's baseline, replacing the previous one.</summary>
    [HttpPost("api/runs/{id:guid}/baseline")]
    [ProducesResponseType<RunResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<RunResponse>> MarkBaseline(Guid id, CancellationToken cancellationToken)
    {
        var run = await db.Runs.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, cancellationToken);
        if (run is null)
        {
            return NotFound();
        }

        if (run.Status != RunStatus.Completed)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: "Only a completed run can be the baseline.");
        }

        if (run.ScenarioId is not { } scenarioId)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: "The scenario of this run was deleted, so it can't have a baseline.");
        }

        if (!run.IsBaseline)
        {
            var userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
            try
            {
                await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
                {
                    await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
                    var previous = await db.Runs.Where(r => r.ScenarioId == scenarioId && r.IsBaseline).Select(r => (Guid?)r.Id).SingleOrDefaultAsync(cancellationToken);
                    await db.Runs.Where(r => r.ScenarioId == scenarioId && r.IsBaseline)
                        .ExecuteUpdateAsync(r => r.SetProperty(x => x.IsBaseline, false), cancellationToken);
                    await db.Runs.Where(r => r.Id == id).ExecuteUpdateAsync(r => r.SetProperty(x => x.IsBaseline, true), cancellationToken);
                    AuditLog.Add(db, clock.GetUtcNow(), userId, "run.baseline", nameof(Run), id, new { scenarioId, previousBaselineRunId = previous });
                    await db.SaveChangesAsync(cancellationToken);
                    await transaction.CommitAsync(cancellationToken);
                    db.ChangeTracker.Clear();
                });
            }
            catch (Exception e) when (e is DbUpdateException or SqlException { Number: 2601 or 2627 })
            {
                // Two marks for the same scenario at once: the unique index let exactly one of them win.
                return Problem(statusCode: StatusCodes.Status409Conflict, title: "Another run was just marked as the baseline. Reload and try again.");
            }

            run.IsBaseline = true;
        }

        return RunsController.ToResponse(run);
    }

    /// <summary>The baseline of this run's scenario (possibly the run itself).</summary>
    [HttpGet("api/runs/{id:guid}/baseline")]
    [ProducesResponseType<RunResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<RunResponse>> GetBaseline(Guid id, CancellationToken cancellationToken)
    {
        var scenarioId = await db.Runs.Where(r => r.Id == id).Select(r => r.ScenarioId).SingleOrDefaultAsync(cancellationToken);
        if (scenarioId is null)
        {
            return NotFound();
        }

        var baseline = await db.Runs.AsNoTracking().SingleOrDefaultAsync(r => r.ScenarioId == scenarioId && r.IsBaseline, cancellationToken);
        return baseline is null ? NotFound() : RunsController.ToResponse(baseline);
    }

    /// <summary>FR-09 AC2: <paramref name="id"/> is the baseline side, <paramref name="otherId"/> the run compared with it.</summary>
    [HttpGet("api/runs/{id:guid}/compare/{otherId:guid}")]
    [ProducesResponseType<RunComparisonResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<RunComparisonResponse>> Compare(Guid id, Guid otherId, CancellationToken cancellationToken)
    {
        var baseline = await db.Runs.SingleOrDefaultAsync(r => r.Id == id, cancellationToken);
        var current = await db.Runs.SingleOrDefaultAsync(r => r.Id == otherId, cancellationToken);
        if (baseline is null || current is null)
        {
            return NotFound();
        }

        if (!RunStateMachine.IsTerminal(baseline.Status) || !RunStateMachine.IsTerminal(current.Status))
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: "Both runs must have ended before they can be compared.");
        }

        var before = (await reports.GetAsync(baseline, cancellationToken)).Summary;
        var after = (await reports.GetAsync(current, cancellationToken)).Summary;
        var overall = RunComparison.Compare(Values(before.Overall), Values(after.Overall));
        // In scenario order (a report lists its steps slowest first), so both sides read the same way.
        var steps = RunComparison.CompareSteps(
            [.. before.Steps.OrderBy(s => s.StepIndex).Select(s => (s.Name, Values(s.Stats)))],
            [.. after.Steps.OrderBy(s => s.StepIndex).Select(s => (s.Name, Values(s.Stats)))]);
        return new RunComparisonResponse(
            Describe(baseline, before),
            Describe(current, after),
            baseline.ScenarioId is not null && baseline.ScenarioId == current.ScenarioId,
            overall.Any(c => c.Regression) || steps.Any(s => s.Changes?.Any(c => c.Regression) == true),
            overall,
            steps);
    }

    private static ComparedValues Values(ReportStats stats) =>
        new(stats.P50Ms, stats.P95Ms, stats.P99Ms, stats.AverageRequestsPerSecond, stats.ErrorRatePercent);

    private static ComparedRun Describe(Run run, RunReportContent summary) => new(
        run.Id, run.ScenarioName, run.Label, run.QueuedAt, run.Status, run.Verdict, run.IsBaseline, run.PeakVirtualUsers, run.PeakArrivalsPerSecond, summary.Overall.Requests, summary.Sentence);
}

public sealed record ComparedRun(
    Guid Id, string ScenarioName, string? Label, DateTimeOffset QueuedAt, RunStatus Status, RunVerdict? Verdict, bool IsBaseline,
    int PeakVirtualUsers, int? PeakArrivalsPerSecond, long Requests, string Sentence);

/// <summary>Latencies in ms, throughput in req/s, error rate in % (§8.1); change in % of the baseline value.</summary>
public sealed record RunComparisonResponse(
    ComparedRun Baseline,
    ComparedRun Current,
    bool SameScenario,
    bool HasRegression,
    IReadOnlyList<MetricChange> Overall,
    IReadOnlyList<StepChange> Steps);
