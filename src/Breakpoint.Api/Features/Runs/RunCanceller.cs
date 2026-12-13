using Breakpoint.Api.Data;
using Breakpoint.Api.Data.Entities;
using Breakpoint.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Breakpoint.Api.Features.Runs;

/// <summary>
/// FR-05 AC4, for the UI and the CI API. A queued run is cancelled at once; an assigned or running one gets
/// <c>CancelRequested</c>, which the agent reads in the answer to its next metrics post (≤ 2 s) and stops.
/// </summary>
public sealed class RunCanceller(AppDbContext db, TimeProvider clock)
{
    public async Task<RunCancelResult> CancelAsync(Guid runId, RunCaller caller, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);
        for (var attempt = 0; ; attempt++)
        {
            // Through the owner filter, and for a CI token also within its project: anything else is a 404.
            var run = await db.Runs.SingleOrDefaultAsync(
                r => r.Id == runId && (caller.ProjectId == null || r.ProjectId == caller.ProjectId), cancellationToken);
            if (run is null)
            {
                return new RunCancelResult(null, StatusCodes.Status404NotFound, null);
            }

            if (RunStateMachine.IsTerminal(run.Status))
            {
                return new RunCancelResult(null, StatusCodes.Status409Conflict, $"The run already ended ({run.Status}).");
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

            AuditLog.Add(db, now, caller.UserId, "run.cancel", nameof(Run), run.Id, new { previousStatus = previous, ciTokenId = caller.CiTokenId });
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return new RunCancelResult(run, StatusCodes.Status202Accepted, null);
            }
            catch (DbUpdateConcurrencyException) when (attempt < 3)
            {
                // The agent or the watchdog changed the run meanwhile: start over with fresh data.
                db.ChangeTracker.Clear();
            }
        }
    }
}

public sealed record RunCancelResult(Run? Run, int StatusCode, string? Title);
