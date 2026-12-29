using Breakpoint.Api.Data;
using Breakpoint.Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Breakpoint.Api.Features.Runs;

/// <summary>What an administrator stops: everything (kill switch) or one account's runs.</summary>
public static class ActiveRuns
{
    /// <summary>
    /// Queued runs are cancelled; assigned and running ones get CancelRequested. The caller saves, and starts over when
    /// a run changed meanwhile. Returns how many there were.
    /// </summary>
    public static async Task<int> StageStopAsync(IQueryable<Run> runs, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var active = await runs.IgnoreQueryFilters([AppDbContext.OwnerFilter])
            .Where(r => RunStateMachine.ActiveStatuses.Contains(r.Status))
            .ToListAsync(cancellationToken);
        foreach (var run in active)
        {
            if (run.Status == RunStatus.Queued)
            {
                RunStateMachine.Transition(run, RunStatus.Cancelled, now);
            }
            else
            {
                run.CancelRequested = true;
            }
        }

        return active.Count;
    }
}
