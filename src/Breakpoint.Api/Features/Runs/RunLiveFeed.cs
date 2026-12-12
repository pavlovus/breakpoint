using Breakpoint.Api.Data.Entities;
using Microsoft.AspNetCore.SignalR;

namespace Breakpoint.Api.Features.Runs;

/// <summary>
/// Pushes run data to the browsers watching a run (FR-07 AC2, §10 step 3). Best effort: a failed push never fails
/// the ingestion or the status change behind it; the page re-reads over REST and loses nothing.
/// </summary>
public sealed partial class RunLiveFeed(IHubContext<RunsHub> hub, ILogger<RunLiveFeed> logger)
{
    public const string PointEvent = "RunPoint";
    public const string StatusEvent = "RunStatusChanged";

    /// <summary>One event per second of the batch: the whole-run point (same shape as the REST series) and every step's rps/p95.</summary>
    public async Task PublishSecondsAsync(Guid runId, IReadOnlyList<RunSecond> rows, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rows);
        try
        {
            var group = hub.Clients.Group(RunsHub.Group(runId));
            foreach (var second in rows.GroupBy(r => r.Second).OrderBy(g => g.Key))
            {
                var whole = second.Single(r => r.StepIndex == RunSecond.AllSteps);
                var steps = second.Where(r => r.StepIndex != RunSecond.AllSteps)
                    .OrderBy(r => r.StepIndex)
                    .Select(r => new StepPoint(r.StepIndex, r.Requests, RunsController.Milliseconds(r.P95Us)))
                    .ToList();
                await group.SendAsync(PointEvent, runId, RunPoint.From(whole), steps, cancellationToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogPublishFailed(ex, runId);
        }
    }

    public async Task PublishStatusAsync(Run run, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);
        try
        {
            await hub.Clients.Group(RunsHub.Group(run.Id)).SendAsync(StatusEvent, RunsController.ToResponse(run), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogPublishFailed(ex, run.Id);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Live update for run {RunId} could not be sent")]
    private partial void LogPublishFailed(Exception exception, Guid runId);
}

/// <summary>One step during one second, live (FR-07 AC2): requests (= rps) and p95 in ms.</summary>
public sealed record StepPoint(int StepIndex, int Requests, double P95Ms);
