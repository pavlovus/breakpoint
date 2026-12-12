using Breakpoint.Api.Data.Entities;
using Breakpoint.Engine.Analysis;

namespace Breakpoint.Api.Features.Runs;

/// <summary>
/// The only place run statuses change (FR-05 AC1). Forward only, with one exception: an <c>Assigned</c> run
/// that its agent never acknowledged goes back to <c>Queued</c> once (AC5, <see cref="ReleaseUnstarted"/>).
/// Concurrent changes are caught by the run's rowversion when saving.
/// </summary>
public static class RunStateMachine
{
    public const int MaxErrorLength = 1000;

    /// <summary>How many agents may be handed a run before it fails with <c>AgentDidNotStart</c>.</summary>
    public const int MaxAssignAttempts = 2;

    public static readonly IReadOnlyList<RunStatus> ActiveStatuses = [RunStatus.Queued, RunStatus.Assigned, RunStatus.Running];

    public static bool IsTerminal(RunStatus status) =>
        status is RunStatus.Completed or RunStatus.Failed or RunStatus.Cancelled or RunStatus.TimedOut;

    public static bool CanTransition(RunStatus from, RunStatus to) => (from, to) switch
    {
        (RunStatus.Queued, RunStatus.Assigned or RunStatus.Cancelled or RunStatus.TimedOut) => true,
        (RunStatus.Assigned, RunStatus.Running or RunStatus.Queued or RunStatus.Failed or RunStatus.Cancelled or RunStatus.TimedOut) => true,
        (RunStatus.Running, RunStatus.Completed or RunStatus.Failed or RunStatus.Cancelled or RunStatus.TimedOut) => true,
        _ => false,
    };

    /// <summary>Applies a transition and the timestamps that belong to it; throws on an illegal one.</summary>
    public static void Transition(Run run, RunStatus to, DateTimeOffset now, RunFailureReason? reason = null, string? error = null)
    {
        ArgumentNullException.ThrowIfNull(run);
        if (!CanTransition(run.Status, to))
        {
            throw new InvalidOperationException($"Run {run.Id} cannot go from {run.Status} to {to}.");
        }

        run.Status = to;
        switch (to)
        {
            case RunStatus.Assigned:
                run.AssignedAt = now;
                break;
            case RunStatus.Queued:
                run.AgentId = null;
                run.AssignedAt = null;
                break;
            case RunStatus.Running:
                run.StartedAt = now;
                run.LastMetricsAt = now;
                break;
            default:
                run.EndedAt = now;
                // Only a run that completed as planned can pass or fail; its caller sets that verdict from the report.
                run.Verdict = to == RunStatus.Completed ? null : RunVerdict.Inconclusive;
                run.FailureReason = to == RunStatus.Failed ? reason : null;
                run.Error = error is { Length: > MaxErrorLength } ? error[..MaxErrorLength] : error;
                break;
        }
    }

    /// <summary>
    /// An <c>Assigned</c> run whose agent never said "started" (no traffic was sent): cancelled if a cancel was
    /// requested meanwhile, otherwise back to the queue unless it was already handed out
    /// <see cref="MaxAssignAttempts"/> times, then <c>Failed(AgentDidNotStart)</c>.
    /// </summary>
    public static void ReleaseUnstarted(Run run, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(run);
        if (run.CancelRequested)
        {
            Transition(run, RunStatus.Cancelled, now);
        }
        else if (run.AssignAttempts < MaxAssignAttempts)
        {
            Transition(run, RunStatus.Queued, now);
        }
        else
        {
            Transition(run, RunStatus.Failed, now, RunFailureReason.AgentDidNotStart, $"The agent did not acknowledge the run ({MaxAssignAttempts} times).");
        }
    }
}
