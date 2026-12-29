using Breakpoint.Api.Data;
using Breakpoint.Api.Features.Reports;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Breakpoint.Api.Features.Runs;

/// <summary>
/// Empties the per-second histograms of old runs (§7.2, ADR-047): they are most of a run's storage, and once the
/// report is stored nothing reads them. Percentiles and counts per second stay, so the charts still work.
/// Runs without a current user, so the owner filter is lifted explicitly.
/// </summary>
public sealed partial class HistogramRetention(
    AppDbContext db, RunReports reports, RunSignals signals, IOptions<RunOptions> options, TimeProvider clock, ILogger<HistogramRetention> logger)
{
    /// <summary>The rest waits for the next idle moment.</summary>
    public const int MaxRunsPerPass = 100;

    /// <summary>Returns how many runs were purged. Stops early when a run is queued: watching runs comes first.</summary>
    public async Task<int> PurgeAsync(CancellationToken cancellationToken)
    {
        var cutoff = clock.GetUtcNow().AddDays(-options.Value.HistogramRetentionDays);
        var candidates = await db.Runs.IgnoreQueryFilters([AppDbContext.OwnerFilter])
            .Where(r => r.EndedAt < cutoff && r.HistogramsPurgedAt == null)
            .OrderBy(r => r.EndedAt)
            .Select(r => r.Id)
            .Take(MaxRunsPerPass)
            .ToListAsync(cancellationToken);

        var purged = 0;
        foreach (var id in candidates)
        {
            if (signals.Active.MayHaveWork)
            {
                break;
            }

            if (await PurgeRunAsync(id, cancellationToken))
            {
                purged++;
            }

            db.ChangeTracker.Clear();
        }

        if (purged > 0)
        {
            LogPurged(purged, options.Value.HistogramRetentionDays);
        }

        return purged;
    }

    private async Task<bool> PurgeRunAsync(Guid id, CancellationToken cancellationToken)
    {
        var run = await db.Runs.IgnoreQueryFilters([AppDbContext.OwnerFilter]).SingleOrDefaultAsync(r => r.Id == id, cancellationToken);
        if (run is null)
        {
            return false;
        }

        // Stores the summary if there is none yet, or one of an older format: the last chance to compute it.
        await reports.GetAsync(run, cancellationToken);
        db.ChangeTracker.Clear();

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            // Marked only while a current summary exists: storing one can fail, and late metrics drop it.
            var now = clock.GetUtcNow();
            var marked = await db.Runs.IgnoreQueryFilters([AppDbContext.OwnerFilter])
                .Where(r => r.Id == id && db.RunSummaries.IgnoreQueryFilters().Any(s => s.RunId == id && s.FormatVersion == RunReports.FormatVersion))
                .ExecuteUpdateAsync(r => r.SetProperty(x => x.HistogramsPurgedAt, now), cancellationToken);
            if (marked == 0)
            {
                return false;
            }

            await db.RunSeconds.IgnoreQueryFilters([AppDbContext.OwnerFilter])
                .Where(s => s.RunId == id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Histogram, Array.Empty<byte>()), cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return true;
        });
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Emptied the per-second histograms of {Runs} run(s) older than {Days} days")]
    private partial void LogPurged(int runs, int days);
}
