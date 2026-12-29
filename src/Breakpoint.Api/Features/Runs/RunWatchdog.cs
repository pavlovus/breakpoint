using Breakpoint.Api.Data;
using Breakpoint.Api.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Breakpoint.Api.Features.Runs;

/// <summary>
/// No stuck runs (FR-05 AC5): one sweep over all non-terminal runs. Runs without a current user, so the
/// owner filter is lifted explicitly.
/// </summary>
public sealed partial class RunWatchdog(
    AppDbContext db, RunSignals signals, IOptions<RunOptions> options, TimeProvider clock, ILogger<RunWatchdog> logger)
{
    /// <summary>Returns how many runs are still active after the sweep.</summary>
    public async Task<int> SweepAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var runs = await db.Runs.IgnoreQueryFilters([AppDbContext.OwnerFilter])
            .Where(r => RunStateMachine.ActiveStatuses.Contains(r.Status))
            .ToListAsync(cancellationToken);

        var active = 0;
        foreach (var run in runs)
        {
            var now = clock.GetUtcNow();
            var changed = Apply(run, now, settings);
            if (changed)
            {
                try
                {
                    await db.SaveChangesAsync(cancellationToken);
                    LogTransition(run.Id, run.Status, run.FailureReason);
                    if (run.Status == RunStatus.Queued)
                    {
                        signals.Queue.Notify();
                    }
                }
                catch (DbUpdateConcurrencyException)
                {
                    // The agent or a user got there first; the next sweep sees the new state.
                    db.Entry(run).State = EntityState.Detached;
                    active++;
                    continue;
                }
            }

            if (!RunStateMachine.IsTerminal(run.Status))
            {
                active++;
            }
        }

        return active;
    }

    private static bool Apply(Run run, DateTimeOffset now, RunOptions settings)
    {
        switch (run.Status)
        {
            case RunStatus.Queued when run.CancelRequested:
                RunStateMachine.Transition(run, RunStatus.Cancelled, now);
                return true;

            case RunStatus.Queued when now - run.QueuedAt > TimeSpan.FromMinutes(settings.QueueTimeoutMinutes):
                RunStateMachine.Transition(run, RunStatus.TimedOut, now, error: "No agent picked the run up in time.");
                return true;

            case RunStatus.Assigned when now - run.AssignedAt > TimeSpan.FromSeconds(settings.AssignTimeoutSeconds):
                RunStateMachine.ReleaseUnstarted(run, now);
                return true;

            case RunStatus.Running when now - (run.LastMetricsAt ?? run.StartedAt) > TimeSpan.FromSeconds(settings.MetricsTimeoutSeconds):
                RunStateMachine.Transition(
                    run, RunStatus.Failed, now, RunFailureReason.AgentLost, $"No metrics from the agent for {settings.MetricsTimeoutSeconds} s.");
                return true;

            case RunStatus.Running when now - run.StartedAt > TimeSpan.FromSeconds(run.PlannedDurationSeconds + settings.OverrunSeconds):
                // The agent gets continue=false on its next post, because the run is no longer Running.
                run.CancelRequested = true;
                RunStateMachine.Transition(run, RunStatus.TimedOut, now, error: "The run took longer than planned.");
                return true;

            default:
                return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Watchdog moved run {RunId} to {Status} ({Reason})")]
    private partial void LogTransition(Guid runId, RunStatus status, RunFailureReason? reason);
}

/// <summary>
/// Sweeps every few seconds, but only while runs may be active: when a sweep finds none, it sleeps until the
/// next run is queued, so an idle platform lets the database auto-pause (§7.2, ADR-034).
/// </summary>
public sealed partial class RunWatchdogService(
    IServiceScopeFactory scopes, RunSignals signals, IOptions<RunOptions> options, ILogger<RunWatchdogService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.WatchdogEnabled)
        {
            return;
        }

        var interval = TimeSpan.FromSeconds(options.Value.WatchdogIntervalSeconds);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await signals.Active.WaitAsync(Timeout.InfiniteTimeSpan, stoppingToken);
                var version = signals.Active.Version;
                await using (var scope = scopes.CreateAsyncScope())
                {
                    var active = await scope.ServiceProvider.GetRequiredService<RunWatchdog>().SweepAsync(stoppingToken);
                    if (active == 0)
                    {
                        signals.Active.MarkEmpty(version);
                        // No run to watch and the database is awake: the moment for housekeeping (ADR-047).
                        await scope.ServiceProvider.GetRequiredService<HistogramRetention>().PurgeAsync(stoppingToken);
                    }
                }

                await Task.Delay(interval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // SQL resuming, transient errors: try again later, never stop watching.
                LogSweepFailed(ex);
                await Task.Delay(interval, stoppingToken).ContinueWith(_ => { }, TaskScheduler.Default);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Watchdog sweep failed")]
    private partial void LogSweepFailed(Exception exception);
}
