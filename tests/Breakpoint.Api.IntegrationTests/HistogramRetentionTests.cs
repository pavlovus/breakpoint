using System.Net;
using Breakpoint.Api.Features.Runs;
using Breakpoint.Api.IntegrationTests.Infrastructure;
using Breakpoint.Contracts.Agents;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Breakpoint.Api.IntegrationTests;

/// <summary>§7.2, ADR-047: old histograms go, everything a user can see stays.</summary>
[Collection(RunHarness.Collection)]
public sealed class HistogramRetentionTests(SqlServerFixture sql)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(RunHarness.AgentClient Agent, Guid RunId)> EndedRunAsync(RunHarness h, RunHarness.AgentClient? agent = null)
    {
        agent ??= await h.RegisterAgentAsync();
        var run = await h.StartRunAsync();
        await agent.NextJobAsync();
        (await agent.StartedAsync(run.Id)).EnsureSuccessStatusCode();
        (await agent.MetricsAsync(run.Id, 0, [.. Enumerable.Range(0, 20).Select(s => RunHarness.Second(s))])).EnsureSuccessStatusCode();
        (await agent.FinishedAsync(run.Id, RunEndReason.Completed)).EnsureSuccessStatusCode();
        // Like the watchdog once it saw no active run: without it the purge gives way to the run it expects.
        MarkIdle(h);
        return (agent, run.Id);
    }

    private static void MarkIdle(RunHarness h)
    {
        var active = h.Factory.Services.GetRequiredService<RunSignals>().Active;
        active.MarkEmpty(active.Version);
    }

    private static async Task<int> PurgeAsync(RunHarness h)
    {
        await using var scope = h.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HistogramRetention>().PurgeAsync(Ct);
    }

    // Counted in memory: EF can't translate the length of a converted column.
    private static async Task<int> HistogramsAsync(RunHarness h, Guid runId)
    {
        var histograms = await h.WithDbAsync(db => db.RunSeconds.IgnoreQueryFilters()
            .Where(s => s.RunId == runId).Select(s => s.Histogram).ToListAsync(Ct));
        return histograms.Count(x => x.Length > 0);
    }

    [Fact]
    public async Task Histograms_are_emptied_after_thirty_days_and_the_report_and_charts_stay_the_same()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var (_, runId) = await EndedRunAsync(h);
        var report = await h.User.GetStringAsync($"/api/runs/{runId}/report", Ct);
        var series = await h.User.GetStringAsync($"/api/runs/{runId}/series", Ct);

        h.Clock.Advance(TimeSpan.FromDays(29));
        var tooEarly = await PurgeAsync(h);
        var kept = await HistogramsAsync(h, runId);
        h.Clock.Advance(TimeSpan.FromDays(2));
        var purged = await PurgeAsync(h);
        var again = await PurgeAsync(h);

        Assert.Equal(0, tooEarly);
        Assert.Equal(60, kept); // 20 s × (2 steps + the total)
        Assert.Equal((1, 0), (purged, again));
        Assert.Equal(0, await HistogramsAsync(h, runId));
        // The login is long expired on the test clock, so read as a fresh session of the same user.
        using var user = await h.LoginAgainAsync();
        Assert.Equal(report, await user.GetStringAsync($"/api/runs/{runId}/report", Ct));
        Assert.Equal(series, await user.GetStringAsync($"/api/runs/{runId}/series", Ct));
    }

    [Theory]
    [InlineData(true)] // never read: ended without the agent's last word, or late metrics dropped it
    [InlineData(false)] // stored by an older version of the report
    public async Task A_missing_or_outdated_summary_is_computed_before_its_source_goes(bool missing)
    {
        await using var h = await RunHarness.StartAsync(sql);
        var (_, runId) = await EndedRunAsync(h);
        await h.WithDbAsync(db => missing
            ? db.RunSummaries.IgnoreQueryFilters().Where(s => s.RunId == runId).ExecuteDeleteAsync(Ct)
            : db.RunSummaries.IgnoreQueryFilters().Where(s => s.RunId == runId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.FormatVersion, 0).SetProperty(x => x.Summary, "{}"), Ct));

        h.Clock.Advance(TimeSpan.FromDays(31));
        var purged = await PurgeAsync(h);
        using var user = await h.LoginAgainAsync();
        var report = await user.GetStringAsync($"/api/runs/{runId}/report", Ct);

        Assert.Equal(1, purged);
        Assert.Contains("\"requests\":400", report, StringComparison.Ordinal);
        Assert.Contains("\"p95Ms\":100", report, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Nothing_can_drop_or_replace_the_summary_of_a_purged_run()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var (agent, runId) = await EndedRunAsync(h);
        h.Clock.Advance(TimeSpan.FromDays(31));
        await PurgeAsync(h);
        // As after a deploy that bumped the format: there is nothing left to recompute it from.
        await h.WithDbAsync(db => db.RunSummaries.IgnoreQueryFilters().Where(s => s.RunId == runId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.FormatVersion, 0), Ct));

        var go = await agent.ContinueAsync(await agent.MetricsAsync(runId, 1, RunHarness.Second(20)));
        var finished = await agent.FinishedAsync(runId, RunEndReason.Completed);
        using var user = await h.LoginAgainAsync();
        var report = await user.GetStringAsync($"/api/runs/{runId}/report", Ct);

        Assert.False(go);
        Assert.Equal(HttpStatusCode.NoContent, finished.StatusCode);
        Assert.Contains("\"requests\":400", report, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_purge_gives_way_to_a_queued_run()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var (_, runId) = await EndedRunAsync(h);
        h.Clock.Advance(TimeSpan.FromDays(31));
        h.Factory.Services.GetRequiredService<RunSignals>().RunQueued();

        var whileQueued = await PurgeAsync(h);
        MarkIdle(h);

        Assert.Equal(0, whileQueued);
        Assert.Equal(60, await HistogramsAsync(h, runId));
        Assert.Equal(1, await PurgeAsync(h));
    }

    [Fact]
    public async Task The_background_watchdog_purges_once_no_run_is_active()
    {
        await using var h = await RunHarness.StartAsync(sql, new Dictionary<string, string?>
        {
            ["Runs:WatchdogEnabled"] = "true",
            ["Runs:WatchdogIntervalSeconds"] = "1",
        });
        var (_, runId) = await EndedRunAsync(h);
        h.Clock.Advance(TimeSpan.FromDays(31));
        h.Factory.Services.GetRequiredService<RunSignals>().Active.Notify();

        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (await HistogramsAsync(h, runId) > 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(200, Ct);
        }

        Assert.Equal(0, await HistogramsAsync(h, runId));
    }
}
