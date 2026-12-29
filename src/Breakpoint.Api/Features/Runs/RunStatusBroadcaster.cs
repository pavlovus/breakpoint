using System.Runtime.CompilerServices;
using Breakpoint.Api.Data.Entities;
using Breakpoint.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Breakpoint.Api.Features.Runs;

/// <summary>
/// Announces every saved change of a run's status or cancel flag to its live viewers (ADR-036), and
/// counts the statuses in the platform metrics. Runs end in many
/// places (agent, watchdog, cancel, kill switch, restart): watching <c>SaveChanges</c> covers all of them, including
/// ones added later. Changes made with raw SQL bypass it (the atomic claim notifies explicitly). None of the status
/// paths save inside an explicit transaction, so "saved" here means committed.
/// </summary>
public sealed class RunStatusBroadcaster(RunLiveFeed feed, PlatformMetrics metrics) : SaveChangesInterceptor
{
    // Per DbContext between "saving" and "saved"; weak, so a context that is never saved doesn't leak.
    private readonly ConditionalWeakTable<DbContext, List<Change>> _pending = [];

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Capture(eventData.Context);
        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Capture(eventData.Context);
        return base.SavingChanges(eventData, result);
    }

    public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        foreach (var (run, statusChanged) in Take(eventData.Context))
        {
            Count(run, statusChanged);
            // Not the request's token: the change is saved, so viewers hear about it even if the caller went away.
            await feed.PublishStatusAsync(run, CancellationToken.None);
        }

        return await base.SavedChangesAsync(eventData, result, cancellationToken);
    }

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        foreach (var (run, statusChanged) in Take(eventData.Context))
        {
            Count(run, statusChanged);
            _ = feed.PublishStatusAsync(run, CancellationToken.None);
        }

        return base.SavedChanges(eventData, result);
    }

    public override void SaveChangesFailed(DbContextErrorEventData eventData) => Take(eventData.Context);

    public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        Take(eventData.Context);
        return Task.CompletedTask;
    }

    private void Capture(DbContext? context)
    {
        if (context is null)
        {
            return;
        }

        // Status changes are plain property sets; make sure the tracker has seen them before asking.
        context.ChangeTracker.DetectChanges();
        var changed = context.ChangeTracker.Entries<Run>()
            .Where(e => e.State == EntityState.Modified && (e.Property(r => r.Status).IsModified || e.Property(r => r.CancelRequested).IsModified))
            .Select(e => new Change(e.Entity, e.Property(r => r.Status).IsModified))
            .ToList();
        _pending.AddOrUpdate(context, changed);
    }

    private void Count(Run run, bool statusChanged)
    {
        if (statusChanged)
        {
            metrics.RunMovedTo(run.Status, run.Verdict, run.FailureReason);
        }
    }

    private List<Change> Take(DbContext? context)
    {
        if (context is null || !_pending.TryGetValue(context, out var runs))
        {
            return [];
        }

        _pending.Remove(context);
        return runs;
    }

    private sealed record Change(Run Run, bool StatusChanged);
}
