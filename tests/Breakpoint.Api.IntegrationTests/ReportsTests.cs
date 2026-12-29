using System.Net;
using System.Net.Http.Json;
using Breakpoint.Api.IntegrationTests.Infrastructure;
using Breakpoint.Contracts.Agents;
using Microsoft.EntityFrameworkCore;

namespace Breakpoint.Api.IntegrationTests;

/// <summary>
/// Run reports (FR-08 AC1/AC2): summary computed at the end or on first read, verdicts, the summary as a cache
/// that late metrics invalidate, isolation.
/// </summary>
[Collection(RunHarness.Collection)]
public sealed class ReportsTests(SqlServerFixture sql)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A run its agent has started, with the harness scenario (2 steps, p95 &lt; 500 ms, 30 s planned).</summary>
    private static async Task<(RunHarness.AgentClient Agent, Guid RunId)> StartedRunAsync(RunHarness h)
    {
        var agent = await h.RegisterAgentAsync();
        var run = await h.StartRunAsync();
        await agent.NextJobAsync();
        (await agent.StartedAsync(run.Id)).EnsureSuccessStatusCode();
        return (agent, run.Id);
    }

    private static async Task PostSecondsAsync(RunHarness.AgentClient agent, Guid runId, long sequence, IEnumerable<int> seconds, long latencyMs = 100, int requests = 10) =>
        (await agent.MetricsAsync(runId, sequence, [.. seconds.Select(s => RunHarness.Second(s, requests, latencyMs))])).EnsureSuccessStatusCode();

    private static Task<HttpResponseMessage> ReportResponseAsync(HttpClient client, Guid runId) => client.GetAsync($"/api/runs/{runId}/report", Ct);

    private static async Task<ReportDto> ReportAsync(RunHarness h, Guid runId)
    {
        var response = await ReportResponseAsync(h.User, runId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ReportDto>(RunHarness.Json, Ct))!;
    }

    private static Task<bool> HasSummaryAsync(RunHarness h, Guid runId) =>
        h.WithDbAsync(db => db.RunSummaries.IgnoreQueryFilters().AnyAsync(s => s.RunId == runId, Ct));

    [Fact]
    public async Task A_completed_run_within_its_thresholds_passes_and_its_report_matches_the_chart_data()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var (agent, runId) = await StartedRunAsync(h);
        await PostSecondsAsync(agent, runId, 0, Enumerable.Range(0, 20));

        (await agent.FinishedAsync(runId, RunEndReason.Completed)).EnsureSuccessStatusCode();
        var storedAtEnd = await HasSummaryAsync(h, runId);
        var report = await ReportAsync(h, runId);
        var again = await ReportAsync(h, runId);
        var series = await h.User.GetFromJsonAsync<RunHarness.PointDto[]>($"/api/runs/{runId}/series", RunHarness.Json, Ct);
        var page = await h.User.GetFromJsonAsync<RunsPageDto>($"/api/projects/{h.ProjectId}/runs", RunHarness.Json, Ct);

        Assert.True(storedAtEnd);
        Assert.Equal(("Completed", "Passed"), (report.Status, report.Verdict));
        var overall = report.Summary.Overall;
        Assert.Equal(400, overall.Requests);
        Assert.Equal(series!.Sum(p => p.Requests), overall.Requests);
        Assert.Equal(100.0, overall.P95Ms);
        Assert.Equal((20, 20.0, 5), (overall.Seconds, overall.AverageRequestsPerSecond, overall.PeakVirtualUsers));
        Assert.Equal(400, overall.StatusCodes["200"]);
        Assert.Equal(["List", "Search"], report.Summary.Steps.Select(s => s.Name));
        var check = Assert.Single(report.Summary.Checks);
        Assert.Equal(("P95LatencyMs", 500.0, 100.0, true), (check.Metric, check.Limit, check.Measured, check.Passed));
        Assert.Equal(2, report.Summary.Windows.Length);
        Assert.Equal(10, report.Summary.CapacityPoint!.StartSecond);
        Assert.StartsWith($"{new Uri(h.Site.HttpOrigin).Authority} handled up to ~5 virtual users (~20 req/s) with p95 under 500 ms", report.Summary.Sentence, StringComparison.Ordinal);
        Assert.Equal(report.ComputedAt, again.ComputedAt);
        Assert.Equal("Passed", Assert.Single(page!.Items).Verdict);
    }

    [Fact]
    public async Task Missing_values_are_errors_in_the_report_and_the_chart()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var (agent, runId) = await StartedRunAsync(h);
        var rows = RunHarness.Second(0);
        rows[0] = rows[0] with { Successes = 6, ExtractionErrors = 4 };
        (await agent.MetricsAsync(runId, 0, rows)).EnsureSuccessStatusCode();
        (await agent.FinishedAsync(runId, RunEndReason.Completed)).EnsureSuccessStatusCode();

        var body = await (await ReportResponseAsync(h.User, runId)).Content.ReadAsStringAsync(Ct);
        var series = await h.User.GetFromJsonAsync<RunHarness.PointDto[]>($"/api/runs/{runId}/series", RunHarness.Json, Ct);

        Assert.Contains("\"extractionErrors\":4", body, StringComparison.Ordinal);
        Assert.Contains("\"kind\":\"ExtractionError\"", body, StringComparison.Ordinal);
        Assert.Equal((20, 4, 20.0), (series![0].Requests, series[0].Errors, series[0].ErrorRatePercent));
    }

    [Fact]
    public async Task A_completed_run_over_its_thresholds_fails_and_says_what_was_breached()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var (agent, runId) = await StartedRunAsync(h);
        await PostSecondsAsync(agent, runId, 0, Enumerable.Range(0, 20), latencyMs: 800);

        (await agent.FinishedAsync(runId, RunEndReason.Completed)).EnsureSuccessStatusCode();
        var report = await ReportAsync(h, runId);

        Assert.Equal("Failed", report.Verdict);
        var check = Assert.Single(report.Summary.Checks);
        Assert.False(check.Passed);
        Assert.Equal(800.0, check.Measured);
        Assert.Null(report.Summary.CapacityPoint);
        Assert.Equal(0, report.Summary.FirstBreach!.StartSecond);
        Assert.Contains("missed p95 under 500 ms from the start", report.Summary.Sentence, StringComparison.Ordinal);
        Assert.Equal("Failed", (await h.GetRunAsync(runId)).Verdict);
    }

    [Fact]
    public async Task A_step_over_its_own_limit_fails_a_run_that_is_fine_as_a_whole()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var created = await h.User.PostAsJsonAsync($"/api/projects/{h.ProjectId}/scenarios", new
        {
            name = "Step limits",
            targetId = h.TargetId,
            definition = new
            {
                steps = new object[]
                {
                    new { name = "List", path = "/a", thresholds = new { p95LatencyMs = 500 } },
                    new { name = "Search", path = "/b", thresholds = new { p95LatencyMs = 50, maxErrorRatePercent = 1 } },
                },
                stages = new[] { new { durationSeconds = 30, targetVirtualUsers = 5 } },
            },
        }, Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var agent = await h.RegisterAgentAsync();
        var run = await h.StartRunAsync((await created.Content.ReadFromJsonAsync<RunHarness.IdDto>(Ct))!.Id);
        await agent.NextJobAsync();
        await agent.StartedAsync(run.Id);
        await PostSecondsAsync(agent, run.Id, 0, Enumerable.Range(0, 20));
        (await agent.FinishedAsync(run.Id, RunEndReason.Completed)).EnsureSuccessStatusCode();

        var report = await ReportAsync(h, run.Id);

        Assert.Equal("Failed", report.Verdict);
        Assert.True(report.Summary.HasThresholds);
        Assert.Equal([("List", true), ("Search", false), ("Search", true)], report.Summary.Checks.Select(c => (c.StepName, c.Passed)));
        Assert.EndsWith("Limits of single steps were missed: Search (p95 100 ms, limit 50 ms).", report.Summary.Sentence, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_cancelled_run_is_inconclusive_but_still_has_a_report_of_what_ran()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var (agent, runId) = await StartedRunAsync(h);
        await PostSecondsAsync(agent, runId, 0, Enumerable.Range(0, 5));
        (await h.User.PostAsync($"/api/runs/{runId}/cancel", null, Ct)).EnsureSuccessStatusCode();

        var keepGoing = await agent.ContinueAsync(await agent.MetricsAsync(runId, 1, RunHarness.Second(5)));
        (await agent.FinishedAsync(runId, RunEndReason.Cancelled)).EnsureSuccessStatusCode();
        var report = await ReportAsync(h, runId);

        Assert.False(keepGoing);
        Assert.Equal(("Cancelled", "Inconclusive"), (report.Status, report.Verdict));
        Assert.Equal(120, report.Summary.Overall.Requests);
    }

    [Fact]
    public async Task A_run_ended_by_the_watchdog_gets_its_summary_on_first_read()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var (agent, runId) = await StartedRunAsync(h);
        await PostSecondsAsync(agent, runId, 0, Enumerable.Range(0, 3));
        h.Clock.Advance(TimeSpan.FromSeconds(20));
        await h.SweepAsync();

        var before = await HasSummaryAsync(h, runId);
        var report = await ReportAsync(h, runId);
        var after = await HasSummaryAsync(h, runId);

        Assert.False(before);
        Assert.Equal(("Failed", "Inconclusive"), (report.Status, report.Verdict));
        Assert.Equal(60, report.Summary.Overall.Requests);
        Assert.True(after);
    }

    [Fact]
    public async Task Metrics_that_arrive_after_the_end_drop_the_summary_and_the_next_read_counts_them()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var (agent, runId) = await StartedRunAsync(h);
        await PostSecondsAsync(agent, runId, 0, Enumerable.Range(0, 10));
        h.Clock.Advance(TimeSpan.FromSeconds(20));
        await h.SweepAsync();
        var first = await ReportAsync(h, runId);

        // The agent was only slow, not dead: its delayed batch still lands.
        await PostSecondsAsync(agent, runId, 1, Enumerable.Range(10, 10));
        var dropped = !await HasSummaryAsync(h, runId);
        var second = await ReportAsync(h, runId);

        Assert.Equal(200, first.Summary.Overall.Requests);
        Assert.True(dropped);
        Assert.Equal(400, second.Summary.Overall.Requests);
    }

    [Fact]
    public async Task A_run_completed_before_verdicts_existed_gets_its_verdict_when_its_report_is_read()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var (agent, runId) = await StartedRunAsync(h);
        await PostSecondsAsync(agent, runId, 0, Enumerable.Range(0, 10));
        (await agent.FinishedAsync(runId, RunEndReason.Completed)).EnsureSuccessStatusCode();
        await h.WithDbAsync(async db =>
        {
            await db.RunSummaries.IgnoreQueryFilters().Where(s => s.RunId == runId).ExecuteDeleteAsync(Ct);
            return await db.Runs.IgnoreQueryFilters().Where(r => r.Id == runId).ExecuteUpdateAsync(r => r.SetProperty(x => x.Verdict, (Engine.Analysis.RunVerdict?)null), Ct);
        });

        var report = await ReportAsync(h, runId);

        Assert.Equal("Passed", report.Verdict);
        Assert.Equal("Passed", (await h.GetRunAsync(runId)).Verdict);
    }

    [Fact]
    public async Task An_active_run_has_no_report_yet_and_another_users_run_is_not_found()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var (agent, runId) = await StartedRunAsync(h);
        await PostSecondsAsync(agent, runId, 0, Enumerable.Range(0, 3));
        var whileRunning = await ReportResponseAsync(h.User, runId);
        (await agent.FinishedAsync(runId, RunEndReason.Completed)).EnsureSuccessStatusCode();
        var (other, _) = await h.Factory.LoginAsNewUserAsync();
        using var anonymous = h.Factory.CreateBrowserClient();

        var foreign = await ReportResponseAsync(other, runId);
        var unauthenticated = await ReportResponseAsync(anonymous, runId);

        Assert.Equal(HttpStatusCode.Conflict, whileRunning.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);
        other.Dispose();
    }

    private sealed record ReportDto(Guid RunId, string Status, string? Verdict, bool AgentSaturated, DateTimeOffset ComputedAt, SummaryDto Summary);

    private sealed record SummaryDto(
        string Sentence, bool HasThresholds, StatsDto Overall, StepDto[] Steps, CheckDto[] Checks, WindowDto[] Windows, WindowDto? CapacityPoint, WindowDto? FirstBreach);

    private sealed record StatsDto(long Requests, int Seconds, double AverageRequestsPerSecond, int PeakVirtualUsers, double P95Ms, Dictionary<string, long> StatusCodes);

    private sealed record StepDto(int StepIndex, string Name, StatsDto Stats);

    private sealed record CheckDto(string Metric, double Limit, double Measured, bool Passed, string? StepName = null);

    private sealed record WindowDto(int StartSecond, int Seconds, bool? MeetsThresholds);

    private sealed record RunsPageDto(RunHarness.RunDto[] Items);
}
