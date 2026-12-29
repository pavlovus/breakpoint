using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Breakpoint.Api.Data;
using Breakpoint.Api.Data.Entities;
using Breakpoint.Api.Features.Reports;
using Breakpoint.Api.Features.Runs;
using Breakpoint.Engine.Analysis;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace Breakpoint.Api.Features.Ci;

/// <summary>
/// The performance gate's API (FR-10 AC2): start a run of a scenario and poll it until it has a verdict. A token
/// reaches only its own project; a run starts with the same checks as in the UI (<see cref="RunStarter"/>).
/// Bearer scheme, so no antiforgery (no cookies, no CSRF surface).
/// </summary>
[ApiController]
[Route("api/ci/runs")]
[Authorize(Policy = CiServiceCollectionExtensions.CiPolicy)]
[IgnoreAntiforgeryToken]
[EnableRateLimiting(CiServiceCollectionExtensions.CiRateLimitPolicy)]
public sealed class CiRunsController(AppDbContext db, RunStarter starter, RunReports reports) : ControllerBase
{
    private Guid ProjectId => Guid.Parse(User.FindFirstValue(CiTokenAuthenticationHandler.ProjectClaim)!);

    /// <summary>The project's owner, narrowed to the token's project; the token id goes into the audit trail.</summary>
    private RunCaller Caller => new(
        Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!),
        RunTrigger.CI,
        ProjectId,
        Guid.Parse(User.FindFirstValue(CiTokenAuthenticationHandler.TokenClaim)!));

    [HttpPost]
    [ProducesResponseType<CiRunResponse>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<CiRunResponse>> Start(StartCiRunRequest request, CancellationToken cancellationToken)
    {
        var result = await starter.StartAsync(request.ScenarioId!.Value, Caller, request.Label, cancellationToken);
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

        if (result.Run is not { } run)
        {
            return Problem(statusCode: result.StatusCode, title: result.Title);
        }

        var response = ToResponse(run, null);
        return Accepted(response.StatusUrl, response);
    }

    /// <summary>
    /// Status and verdict; once the run ended, also the report's headline numbers. With
    /// <paramref name="maxP95RegressionPercent"/> also how its p95 compares with the scenario's baseline (FR-09 AC3). That
    /// is the pipeline's rule, not the scenario's: the run keeps the verdict its thresholds gave it.
    /// </summary>
    [HttpGet("{id:guid}")]
    [ProducesResponseType<CiRunResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<CiRunResponse>> Get(
        Guid id, [FromQuery, Range(0, 1000)] double? maxP95RegressionPercent, CancellationToken cancellationToken)
    {
        // The owner filter keeps other users' runs out; the project check keeps the owner's other projects out.
        var run = await db.Runs.SingleOrDefaultAsync(r => r.Id == id && r.ProjectId == ProjectId, cancellationToken);
        if (run is null)
        {
            return NotFound();
        }

        CiRunSummary? summary = null;
        CiRunBaseline? baseline = null;
        if (RunStateMachine.IsTerminal(run.Status))
        {
            var report = await reports.GetAsync(run, cancellationToken);
            var s = report.Summary;
            summary = new CiRunSummary(
                s.Sentence, s.Overall.Requests, s.Overall.ErrorRatePercent, s.Overall.AverageRequestsPerSecond, s.Overall.PeakVirtualUsers,
                s.Overall.P95Ms, s.Overall.P99Ms, s.Checks);
            if (maxP95RegressionPercent is { } limit)
            {
                baseline = await CompareWithBaselineAsync(run, s.Overall.P95Ms, limit, cancellationToken);
            }
        }

        return ToResponse(run, summary, baseline);
    }

    private async Task<CiRunBaseline> CompareWithBaselineAsync(Run run, double p95Ms, double limit, CancellationToken cancellationToken)
    {
        // Without a scenario (deleted meanwhile) there is no baseline either.
        var baseline = run.ScenarioId is { } scenarioId
            ? await db.Runs.SingleOrDefaultAsync(r => r.ScenarioId == scenarioId && r.IsBaseline, cancellationToken)
            : null;
        if (baseline is null)
        {
            return new CiRunBaseline(null, null, null, limit, Passed: true, ScenarioChanged: false);
        }

        var before = (await reports.GetAsync(baseline, cancellationToken)).Summary.Overall.P95Ms;
        return new CiRunBaseline(
            baseline.Id,
            before,
            RunComparison.Change(ComparedMetric.P95Ms, before, p95Ms).ChangePercent,
            limit,
            RunComparison.IsWithin(before, p95Ms, limit),
            baseline.ScenarioSnapshot != run.ScenarioSnapshot);
    }

    /// <summary>
    /// The script's way out (FR-10 AC3): when it times out or the pipeline is cancelled, the run must not go on
    /// (or start later) without anyone watching it.
    /// </summary>
    [HttpPost("{id:guid}/cancel")]
    [ProducesResponseType<CiRunResponse>(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<CiRunResponse>> Cancel(Guid id, [FromServices] RunCanceller canceller, CancellationToken cancellationToken)
    {
        var result = await canceller.CancelAsync(id, Caller, cancellationToken);
        return result.Run is { } run ? Accepted(ToResponse(run, null)) : Problem(statusCode: result.StatusCode, title: result.Title);
    }

    private CiRunResponse ToResponse(Run run, CiRunSummary? summary, CiRunBaseline? baseline = null)
    {
        // This host as the pipeline reached it (forwarded headers make it https behind App Service).
        var origin = $"{Request.Scheme}://{Request.Host}";
        return new CiRunResponse(
            run.Id, run.Status, run.Verdict, run.PlannedDurationSeconds, run.Label, run.FailureReason, run.Error,
            $"{origin}/api/ci/runs/{run.Id}", $"{origin}/runs/{run.Id}", summary, baseline);
    }
}

public sealed record StartCiRunRequest([Required] Guid? ScenarioId, [MaxLength(100)] string? Label);

/// <summary>The same shape from start and poll, so a script reads one format.</summary>
public sealed record CiRunResponse(
    Guid RunId,
    RunStatus Status,
    RunVerdict? Verdict,
    int PlannedDurationSeconds,
    string? Label,
    RunFailureReason? FailureReason,
    string? Error,
    string StatusUrl,
    string ReportUrl,
    CiRunSummary? Summary,
    CiRunBaseline? Baseline = null);

/// <summary>
/// p95 against the scenario's baseline. No baseline run (<see cref="RunId"/> null) passes: the first run of a scenario
/// has nothing to regress from. <see cref="ScenarioChanged"/>: the two runs did not have the same load and steps.
/// </summary>
public sealed record CiRunBaseline(
    Guid? RunId, double? P95Ms, double? ChangePercent, double MaxRegressionPercent, bool Passed, bool ScenarioChanged);

/// <summary>What a pipeline log should show. Latencies in ms with 1 decimal (§8.1).</summary>
public sealed record CiRunSummary(
    string Sentence,
    long Requests,
    double ErrorRatePercent,
    double AverageRequestsPerSecond,
    int PeakVirtualUsers,
    double P95Ms,
    double P99Ms,
    IReadOnlyList<ReportCheck> Checks);
