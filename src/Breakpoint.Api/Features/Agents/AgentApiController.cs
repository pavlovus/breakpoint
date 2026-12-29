using System.Text.Json;
using Breakpoint.Api.Data;
using Breakpoint.Api.Data.Entities;
using Breakpoint.Api.Features.Reports;
using Breakpoint.Api.Features.Runs;
using Breakpoint.Api.Features.Scenarios;
using Breakpoint.Api.Infrastructure;
using Breakpoint.Contracts;
using Breakpoint.Contracts.Agents;
using Breakpoint.Contracts.Scenarios;
using Breakpoint.Engine.Analysis;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Breakpoint.Api.Features.Agents;

/// <summary>
/// The pull protocol of the load agent (§8.2, ADR-020). Bearer-style scheme, so no antiforgery (no cookies,
/// no CSRF surface). Every run lookup is scoped to the calling agent: another agent's run is a 404.
/// </summary>
[ApiController]
[Route("api/agent")]
[Authorize(Policy = AgentsServiceCollectionExtensions.AgentPolicy)]
[IgnoreAntiforgeryToken]
[EnableRateLimiting(AgentsServiceCollectionExtensions.AgentRateLimitPolicy)]
public sealed partial class AgentApiController(
    AppDbContext db,
    RunSignals signals,
    KillSwitch killSwitch,
    AgentPresence presence,
    RunReports reports,
    RunLiveFeed liveFeed,
    PlatformMetrics metrics,
    ScenarioSecrets secrets,
    IOptions<SafetyLimits> limits,
    IOptions<AgentsOptions> agentsOptions,
    TimeProvider clock,
    ILogger<AgentApiController> logger) : ControllerBase
{
    /// <summary>§17: a metrics batch is small; the limit applies to the decompressed body (gzip bombs).</summary>
    public const int MaxMetricsBytes = 4 * 1024 * 1024;

    private static readonly TimeSpan SkippedRunRetryDelay = TimeSpan.FromMilliseconds(100);

    private Guid AgentId => Guid.Parse(User.FindFirst(AgentAuthenticationHandler.AgentIdClaim)!.Value);

    /// <summary>FR-11 AC3. Kept in memory; written to SQL only when it is news (ADR-034).</summary>
    [HttpPost("heartbeat")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Heartbeat(HeartbeatRequest heartbeat, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var version = heartbeat.Version is { Length: > 50 } v ? v[..50] : heartbeat.Version ?? "unknown";
        var record = new AgentHeartbeat(now, version, heartbeat.CpuPercent, heartbeat.MemoryMb, heartbeat.OpenSockets, heartbeat.CurrentRunId);
        if (presence.Record(AgentId, record))
        {
            await db.Agents.Where(a => a.Id == AgentId)
                .ExecuteUpdateAsync(a => a.SetProperty(x => x.LastHeartbeatAt, now).SetProperty(x => x.Version, version), cancellationToken);
        }

        return NoContent();
    }

    /// <summary>
    /// Long poll (≤ 20 s): answers a job as soon as one is queued, otherwise 204. While nothing may be queued
    /// it waits on an in-memory signal and does not touch SQL (ADR-034).
    /// </summary>
    [HttpPost("jobs/next")]
    [ProducesResponseType<AgentJob>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> NextJob(CancellationToken cancellationToken)
    {
        var agentId = AgentId;
        var pollFor = TimeSpan.FromSeconds(agentsOptions.Value.LongPollSeconds);
        var deadline = clock.GetTimestamp();
        while (true)
        {
            var remaining = pollFor - clock.GetElapsedTime(deadline);
            if (remaining <= TimeSpan.Zero)
            {
                return NoContent();
            }

            if (await killSwitch.IsOnAsync(db, cancellationToken))
            {
                // Hold the poll anyway, so the agent doesn't spin.
                await Task.Delay(remaining, clock, cancellationToken);
                return NoContent();
            }

            if (signals.Queue.MayHaveWork)
            {
                var version = signals.Queue.Version;
                if (await TryAssignAsync(agentId, cancellationToken) is { } job)
                {
                    return Ok(job);
                }

                if (await AnyQueuedAsync(cancellationToken))
                {
                    // The claim skipped a run that another transaction holds right now (READPAST): calling the queue
                    // empty would leave that run waiting until the next one is queued.
                    await Task.Delay(SkippedRunRetryDelay, cancellationToken);
                    continue;
                }

                signals.Queue.MarkEmpty(version);
            }

            await signals.Queue.WaitAsync(remaining, cancellationToken);
        }
    }

    /// <summary>The agent took the job and starts now. Answer <c>continue=false</c> = don't start.</summary>
    [HttpPost("runs/{id:guid}/started")]
    [ProducesResponseType<ContinueResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ContinueResponse>> Started(Guid id, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            var run = await FindOwnRunAsync(id, cancellationToken);
            if (run is null)
            {
                return NotFound();
            }

            var now = clock.GetUtcNow();
            if (run.Status == RunStatus.Assigned)
            {
                if (run.CancelRequested || await killSwitch.IsOnAsync(db, cancellationToken))
                {
                    RunStateMachine.Transition(run, RunStatus.Cancelled, now);
                }
                else
                {
                    RunStateMachine.Transition(run, RunStatus.Running, now);
                }

                try
                {
                    await db.SaveChangesAsync(cancellationToken);
                }
                catch (DbUpdateConcurrencyException) when (attempt < 3)
                {
                    db.ChangeTracker.Clear();
                    continue;
                }
            }

            return new ContinueResponse(await ShouldContinueAsync(run, cancellationToken));
        }
    }

    /// <summary>
    /// FR-06 AC6 / §10: idempotent upsert of the batch's seconds (a retry rewrites identical rows), then the
    /// answer carries the cancel signal. Late data for an already ended run is still stored, and drops the run's
    /// summary, which the next read computes again from all rows (ADR-035).
    /// </summary>
    [HttpPost("runs/{id:guid}/metrics")]
    [RequestSizeLimit(MaxMetricsBytes)]
    [ProducesResponseType<ContinueResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ContinueResponse>> Metrics(Guid id, MetricsBatch batch, CancellationToken cancellationToken)
    {
        var run = await FindOwnRunAsync(id, cancellationToken, tracking: false);
        if (run is null)
        {
            return NotFound();
        }

        if (run.Status is RunStatus.Queued or RunStatus.Assigned)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: "The run was not started.");
        }

        if (run.HistogramsPurgedAt is not null)
        {
            // Weeks after its end: storing the rows would drop a summary that can't be computed again (ADR-047).
            return new ContinueResponse(false);
        }

        using var activity = PlatformActivities.Source.StartActivity("metrics.ingest");
        activity?.SetTag("run.id", run.Id.ToString());
        var startedAt = clock.GetTimestamp();
        var definition = JsonSerializer.Deserialize<ScenarioDefinition>(run.ScenarioSnapshot, ScenariosController.DefinitionJson)!;
        var rows = MetricsBatchReader.Read(
            run.Id, batch, definition.Steps.Count, run.PlannedDurationSeconds, limits.Value.MaxVirtualUsers, out var error);
        if (rows is null)
        {
            LogBatchRejected(run.Id, error);
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid metrics batch.", detail: error);
        }

        var seconds = rows.Select(r => r.Second).Distinct().ToList();
        var now = clock.GetUtcNow();
        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            // Retried as a whole by the execution strategy: start from a clean change tracker each time.
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            await db.RunSeconds.IgnoreQueryFilters([AppDbContext.OwnerFilter])
                .Where(s => s.RunId == run.Id && seconds.Contains(s.Second))
                .ExecuteDeleteAsync(cancellationToken);
            db.RunSeconds.AddRange(rows);
            await db.SaveChangesAsync(cancellationToken);
            // Unconditional (a PK lookup): the run may have ended since it was read above.
            await db.RunSummaries.IgnoreQueryFilters([AppDbContext.OwnerFilter])
                .Where(s => s.RunId == run.Id)
                .ExecuteDeleteAsync(cancellationToken);
            if (run.Status == RunStatus.Running)
            {
                // Bypasses the rowversion on purpose: "alive" must not lose against a concurrent cancel.
                await db.Runs.IgnoreQueryFilters([AppDbContext.OwnerFilter])
                    .Where(r => r.Id == run.Id && r.Status == RunStatus.Running)
                    .ExecuteUpdateAsync(r => r.SetProperty(x => x.LastMetricsAt, now), cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        });

        metrics.BatchStored(clock.GetElapsedTime(startedAt));
        await liveFeed.PublishSecondsAsync(run.Id, rows, cancellationToken);

        return new ContinueResponse(await ShouldContinueAsync(run, cancellationToken));
    }

    /// <summary>
    /// The agent's final word. Idempotent: a run that already ended (watchdog, cancel) stays as it is. Every metrics
    /// batch was delivered before this call, so the summary is computed here, in the same transaction as the end
    /// (FR-08 AC1), and a completed run gets its verdict from it.
    /// </summary>
    [HttpPost("runs/{id:guid}/finished")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Finished(Guid id, RunFinishedRequest finished, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            var run = await FindOwnRunAsync(id, cancellationToken);
            if (run is null)
            {
                return NotFound();
            }

            if (run.HistogramsPurgedAt is not null)
            {
                // Ended weeks ago, and its summary can't be computed again (ADR-047).
                return NoContent();
            }

            run.AgentSaturated |= finished.AgentSaturated;
            var ending = !RunStateMachine.IsTerminal(run.Status);
            if (ending)
            {
                var now = clock.GetUtcNow();
                var (status, reason) = (finished.Reason, run.Status) switch
                {
                    (RunEndReason.Completed, RunStatus.Running) => (RunStatus.Completed, (RunFailureReason?)null),
                    (RunEndReason.Cancelled, _) => (RunStatus.Cancelled, null),
                    _ => (RunStatus.Failed, RunFailureReason.AgentError),
                };
                RunStateMachine.Transition(run, status, now, reason, finished.Error);
                AuditLog.Add(db, now, null, "run.end", nameof(Run), run.Id, new { status, reason, agentId = AgentId });
            }

            var (_, verdict) = await reports.StageSummaryAsync(run, cancellationToken);
            if (run.Status == RunStatus.Completed)
            {
                run.Verdict = verdict;
            }

            try
            {
                await db.SaveChangesAsync(cancellationToken);
                if (ending)
                {
                    // One entry per run that ran: docs/kql/runs-by-verdict.kql counts gate failures from it (§16.4).
                    LogRunEnded(run.Id, run.Status, run.Verdict, run.Trigger, AgentId);
                }

                return NoContent();
            }
            catch (DbUpdateException) when (attempt < 3)
            {
                // A concurrent change of the run (rowversion), or a report read that stored the summary first
                // (duplicate key): start over with fresh data.
                db.ChangeTracker.Clear();
            }
        }
    }

    /// <summary>
    /// Atomic claim (FR-05 AC3): <c>UPDLOCK</c> keeps two agents from taking the same row, <c>READPAST</c> lets a
    /// second agent skip a row being claimed instead of waiting. The WHERE makes it the legal
    /// <c>Queued → Assigned</c> transition. Before that, runs this agent still holds are stale, because an agent
    /// only asks for work when idle: a <c>Running</c> one means it restarted mid-run (→ AgentLost); an
    /// <c>Assigned</c> one sent no traffic yet (a restart, or the job response got lost) and is released, so the
    /// claim below usually hands the same run straight back.
    /// </summary>
    private async Task<AgentJob?> TryAssignAsync(Guid agentId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var stale = await db.Runs.IgnoreQueryFilters([AppDbContext.OwnerFilter])
            .Where(r => r.AgentId == agentId && (r.Status == RunStatus.Assigned || r.Status == RunStatus.Running))
            .ToListAsync(cancellationToken);
        var lost = new List<Guid>();
        foreach (var run in stale)
        {
            if (run.Status == RunStatus.Assigned)
            {
                RunStateMachine.ReleaseUnstarted(run, now);
            }
            else
            {
                RunStateMachine.Transition(run, RunStatus.Failed, now, RunFailureReason.AgentLost, "The agent restarted during the run.");
                lost.Add(run.Id);
            }
        }

        if (stale.Count > 0)
        {
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                // Same Reason property as the watchdog's AgentLost, so one alert query sees both paths (§16.3).
                foreach (var runId in lost)
                {
                    LogAgentRestarted(runId, RunStatus.Failed, RunFailureReason.AgentLost, agentId);
                }
            }
            catch (DbUpdateConcurrencyException)
            {
                // Someone else ended them meanwhile; fine either way.
            }

            db.ChangeTracker.Clear();
        }

        var claimed = await db.Database.SqlQuery<Guid>($"""
            WITH next AS (
                SELECT TOP (1) [Id], [Status], [AgentId], [AssignedAt], [AssignAttempts]
                FROM [Runs] WITH (UPDLOCK, READPAST, ROWLOCK)
                WHERE [Status] = N'Queued' AND [CancelRequested] = CAST(0 AS bit)
                ORDER BY [QueuedAt])
            UPDATE next
            SET [Status] = N'Assigned', [AgentId] = {agentId}, [AssignedAt] = {now}, [AssignAttempts] = [AssignAttempts] + 1
            OUTPUT inserted.[Id] AS [Value];
            """).ToListAsync(cancellationToken);

        if (claimed.Count == 0)
        {
            return null;
        }

        var assigned = await db.Runs.IgnoreQueryFilters([AppDbContext.OwnerFilter]).AsNoTracking()
            .SingleAsync(r => r.Id == claimed[0], cancellationToken);
        if (!secrets.TryReveal(assigned.ScenarioSnapshot, out var definition))
        {
            // Only if the key ring was lost after the start check: end this run, then look for the next one.
            db.Runs.Attach(assigned);
            RunStateMachine.Transition(
                assigned, RunStatus.Failed, now, RunFailureReason.AgentError, "A secret header of the scenario could not be decrypted.");
            await db.SaveChangesAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return await TryAssignAsync(agentId, cancellationToken);
        }

        LogAssigned(assigned.Id, agentId);
        // Raw SQL bypasses the SaveChanges broadcaster (ADR-036).
        await liveFeed.PublishStatusAsync(assigned, cancellationToken);
        return new AgentJob(assigned.Id, assigned.TargetOrigin, definition, limits.Value);
    }

    /// <summary>
    /// Is a claimable run there at all, locked or not? <c>NOLOCK</c>, so it neither waits for the lock nor skips the
    /// row; a dirty read only costs one more claim attempt.
    /// </summary>
    private async Task<bool> AnyQueuedAsync(CancellationToken cancellationToken) =>
        (await db.Database.SqlQuery<int>($"""
            SELECT TOP (1) 1 AS [Value] FROM [Runs] WITH (NOLOCK)
            WHERE [Status] = N'Queued' AND [CancelRequested] = CAST(0 AS bit)
            """).ToListAsync(cancellationToken)).Count > 0;

    private Task<Run?> FindOwnRunAsync(Guid id, CancellationToken cancellationToken, bool tracking = true)
    {
        var agentId = AgentId;
        var runs = db.Runs.IgnoreQueryFilters([AppDbContext.OwnerFilter]);
        return (tracking ? runs : runs.AsNoTracking()).SingleOrDefaultAsync(r => r.Id == id && r.AgentId == agentId, cancellationToken);
    }

    private async Task<bool> ShouldContinueAsync(Run run, CancellationToken cancellationToken)
    {
        if (run.Status != RunStatus.Running || await killSwitch.IsOnAsync(db, cancellationToken))
        {
            return false;
        }

        // The snapshot read for the batch may be a second old: ask SQL for the current cancel flag.
        return !await db.Runs.IgnoreQueryFilters([AppDbContext.OwnerFilter])
            .AnyAsync(r => r.Id == run.Id && (r.CancelRequested || r.Status != RunStatus.Running), cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Run {RunId} assigned to agent {AgentId}")]
    private partial void LogAssigned(Guid runId, Guid agentId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Run {RunId}: metrics batch rejected: {Error}")]
    private partial void LogBatchRejected(Guid runId, string? error);

    [LoggerMessage(Level = LogLevel.Information, Message = "Run {RunId} ended {Status} with verdict {Verdict} ({Trigger}) on agent {AgentId}")]
    private partial void LogRunEnded(Guid runId, RunStatus status, RunVerdict? verdict, RunTrigger trigger, Guid agentId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Run {RunId} moved to {Status} ({Reason}): agent {AgentId} restarted during the run")]
    private partial void LogAgentRestarted(Guid runId, RunStatus status, RunFailureReason reason, Guid agentId);
}
