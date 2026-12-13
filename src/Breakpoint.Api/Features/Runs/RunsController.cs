using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text.Json;
using Breakpoint.Api.Data;
using Breakpoint.Api.Data.Entities;
using Breakpoint.Api.Features.Scenarios;
using Breakpoint.Api.Infrastructure;
using Breakpoint.Contracts.Scenarios;
using Breakpoint.Engine.Analysis;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace Breakpoint.Api.Features.Runs;

/// <summary>Start, list, read, chart and cancel runs (FR-05). Everything goes through the owner filter.</summary>
[ApiController]
public sealed class RunsController(AppDbContext db, RunStarter starter, TimeProvider clock) : ControllerBase
{
    public const string StartRateLimitPolicy = "run-start";
    public const int MaxPageSize = 100;

    [HttpPost("api/scenarios/{scenarioId:guid}/runs")]
    [EnableRateLimiting(StartRateLimitPolicy)]
    [ProducesResponseType<RunResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<RunResponse>> Start(Guid scenarioId, StartRunRequest? request, CancellationToken cancellationToken)
    {
        var userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var result = await starter.StartAsync(scenarioId, new RunStartCaller(userId, RunTrigger.Manual), request?.Label, cancellationToken);
        if (result.Errors is { } errors)
        {
            foreach (var (key, messages) in errors)
            {
                foreach (var message in messages)
                {
                    ModelState.AddModelError(key, message);
                }
            }

            return ValidationProblem(ModelState);
        }

        return result.Run is { } run
            ? CreatedAtAction(nameof(Get), new { id = run.Id }, ToResponse(run))
            : Problem(statusCode: result.StatusCode, title: result.Title);
    }

    [HttpGet("api/projects/{projectId:guid}/runs")]
    [ProducesResponseType<RunPage>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<RunPage>> List(
        Guid projectId, [FromQuery, Range(1, int.MaxValue)] int page = 1, [FromQuery, Range(1, MaxPageSize)] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        if (!await db.Projects.AnyAsync(p => p.Id == projectId, cancellationToken))
        {
            return NotFound();
        }

        var query = db.Runs.AsNoTracking().Where(r => r.ProjectId == projectId);
        var total = await query.CountAsync(cancellationToken);
        var runs = await query
            .OrderByDescending(r => r.QueuedAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);
        return new RunPage(runs.ConvertAll(ToResponse), page, pageSize, total);
    }

    [HttpGet("api/runs/{id:guid}")]
    [ProducesResponseType<RunResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<RunResponse>> Get(Guid id, CancellationToken cancellationToken)
    {
        var run = await db.Runs.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, cancellationToken);
        return run is null ? NotFound() : ToResponse(run);
    }

    /// <summary>
    /// The scenario the run executed: its immutable snapshot (ADR-006), so the run page shows the thresholds and
    /// step names that applied to this run even after the scenario was edited or deleted.
    /// </summary>
    [HttpGet("api/runs/{id:guid}/scenario")]
    [ProducesResponseType<ScenarioDefinition>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ScenarioDefinition>> Scenario(Guid id, CancellationToken cancellationToken)
    {
        var snapshot = await db.Runs.AsNoTracking().Where(r => r.Id == id).Select(r => r.ScenarioSnapshot).SingleOrDefaultAsync(cancellationToken);
        return snapshot is null ? NotFound() : JsonSerializer.Deserialize<ScenarioDefinition>(snapshot, ScenariosController.DefinitionJson)!;
    }

    /// <summary>Per-second points for the charts (FR-07 AC3: late joiners load history here). <c>stepIndex=-1</c> = all steps.</summary>
    [HttpGet("api/runs/{id:guid}/series")]
    [ProducesResponseType<IReadOnlyList<RunPoint>>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<RunPoint>>> Series(
        Guid id, [FromQuery, Range(RunSecond.AllSteps, 9)] int stepIndex = RunSecond.AllSteps, CancellationToken cancellationToken = default)
    {
        if (!await db.Runs.AnyAsync(r => r.Id == id, cancellationToken))
        {
            return NotFound();
        }

        var rows = await db.RunSeconds.AsNoTracking()
            .Where(s => s.RunId == id && s.StepIndex == stepIndex)
            .OrderBy(s => s.Second)
            .Select(s => new
            {
                s.Second,
                s.ActiveVirtualUsers,
                s.Requests,
                Errors = s.HttpErrors + s.Timeouts + s.ConnectionErrors,
                s.P50Us,
                s.P95Us,
                s.P99Us,
                s.MaxUs,
            })
            .ToListAsync(cancellationToken);

        return rows.ConvertAll(r => RunPoint.Create(r.Second, r.ActiveVirtualUsers, r.Requests, r.Errors, r.P50Us, r.P95Us, r.P99Us, r.MaxUs));
    }

    /// <summary>
    /// FR-05 AC4. A queued run is cancelled at once; an assigned or running one gets <c>CancelRequested</c>,
    /// which the agent reads in the answer to its next metrics post (≤ 2 s) and stops.
    /// </summary>
    [HttpPost("api/runs/{id:guid}/cancel")]
    [ProducesResponseType<RunResponse>(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<RunResponse>> Cancel(Guid id, CancellationToken cancellationToken)
    {
        var userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        for (var attempt = 0; ; attempt++)
        {
            var run = await db.Runs.SingleOrDefaultAsync(r => r.Id == id, cancellationToken);
            if (run is null)
            {
                return NotFound();
            }

            if (RunStateMachine.IsTerminal(run.Status))
            {
                return Problem(statusCode: StatusCodes.Status409Conflict, title: $"The run already ended ({run.Status}).");
            }

            var now = clock.GetUtcNow();
            var previous = run.Status;
            if (run.Status == RunStatus.Queued)
            {
                RunStateMachine.Transition(run, RunStatus.Cancelled, now);
            }
            else
            {
                run.CancelRequested = true;
            }

            AuditLog.Add(db, now, userId, "run.cancel", nameof(Run), run.Id, new { previousStatus = previous });
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return Accepted(ToResponse(run));
            }
            catch (DbUpdateConcurrencyException) when (attempt < 3)
            {
                // The agent or the watchdog changed the run meanwhile: start over with fresh data.
                db.ChangeTracker.Clear();
            }
        }
    }

    internal static double Milliseconds(long microseconds) => Math.Round(microseconds / 1000.0, 1);

    internal static RunResponse ToResponse(Run run) => new(
        run.Id,
        run.ProjectId,
        run.ScenarioId,
        run.ScenarioName,
        run.TargetOrigin,
        run.Status,
        run.CancelRequested,
        run.Trigger,
        run.Label,
        run.QueuedAt,
        run.StartedAt,
        run.EndedAt,
        run.PlannedDurationSeconds,
        run.PeakVirtualUsers,
        run.FailureReason,
        run.Error,
        run.AgentSaturated,
        run.Verdict);
}

public sealed record StartRunRequest([MaxLength(100)] string? Label);

public sealed record RunResponse(
    Guid Id,
    Guid ProjectId,
    Guid? ScenarioId,
    string ScenarioName,
    string TargetOrigin,
    RunStatus Status,
    bool CancelRequested,
    RunTrigger Trigger,
    string? Label,
    DateTimeOffset QueuedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? EndedAt,
    int PlannedDurationSeconds,
    int PeakVirtualUsers,
    RunFailureReason? FailureReason,
    string? Error,
    bool AgentSaturated,
    RunVerdict? Verdict);

public sealed record RunPage(IReadOnlyList<RunResponse> Items, int Page, int PageSize, int Total);

/// <summary>One second of a run; latencies in ms with 1 decimal (§8.1). The REST series and the live feed send the same shape.</summary>
public sealed record RunPoint(
    int Second, int ActiveVirtualUsers, int Requests, int Errors, double ErrorRatePercent, double P50Ms, double P95Ms, double P99Ms, double MaxMs)
{
    public static RunPoint Create(int second, int activeVirtualUsers, int requests, int errors, long p50Us, long p95Us, long p99Us, long maxUs) => new(
        second,
        activeVirtualUsers,
        requests,
        errors,
        requests == 0 ? 0 : Math.Round(100.0 * errors / requests, 2),
        RunsController.Milliseconds(p50Us),
        RunsController.Milliseconds(p95Us),
        RunsController.Milliseconds(p99Us),
        RunsController.Milliseconds(maxUs));

    public static RunPoint From(RunSecond row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return Create(row.Second, row.ActiveVirtualUsers, row.Requests, row.HttpErrors + row.Timeouts + row.ConnectionErrors, row.P50Us, row.P95Us, row.P99Us, row.MaxUs);
    }
}
