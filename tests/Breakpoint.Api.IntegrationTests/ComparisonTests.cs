using System.Net;
using System.Net.Http.Json;
using Breakpoint.Api.IntegrationTests.Infrastructure;
using Breakpoint.Contracts.Agents;
using Microsoft.EntityFrameworkCore;

namespace Breakpoint.Api.IntegrationTests;

/// <summary>Baselines and run comparison (FR-09 AC1/AC2/AC4, ADR-039).</summary>
[Collection(RunHarness.Collection)]
public sealed class ComparisonTests(SqlServerFixture sql)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Runs the harness scenario to completion: 20 s with "List" at <paramref name="listMs"/> and "Search" at <paramref name="searchMs"/>.</summary>
    private static async Task<Guid> CompletedRunAsync(RunHarness h, RunHarness.AgentClient agent, long listMs = 100, long searchMs = 100, Guid? scenarioId = null)
    {
        var run = await h.StartRunAsync(scenarioId);
        Assert.Equal(run.Id, (await agent.NextJobAsync())!.RunId);
        (await agent.StartedAsync(run.Id)).EnsureSuccessStatusCode();
        var seconds = Enumerable.Range(0, 20).Select(s => new[] { RunHarness.Second(s, 10, listMs)[0], RunHarness.Second(s, 10, searchMs)[1] }).ToArray();
        (await agent.MetricsAsync(run.Id, 0, seconds)).EnsureSuccessStatusCode();
        (await agent.FinishedAsync(run.Id, RunEndReason.Completed)).EnsureSuccessStatusCode();
        return run.Id;
    }

    private static Task<HttpResponseMessage> MarkAsync(RunHarness h, Guid runId) => h.User.PostAsync($"/api/runs/{runId}/baseline", null, Ct);

    [Fact]
    public async Task Marking_a_baseline_replaces_the_previous_one_of_the_scenario()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var agent = await h.RegisterAgentAsync();
        var first = await CompletedRunAsync(h, agent);
        var second = await CompletedRunAsync(h, agent);

        var markFirst = await MarkAsync(h, first);
        var markSecond = await MarkAsync(h, second);
        var again = await MarkAsync(h, second);
        var fromFirst = await h.User.GetFromJsonAsync<BaselineDto>($"/api/runs/{first}/baseline", RunHarness.Json, Ct);
        var page = await h.User.GetFromJsonAsync<PageDto>($"/api/projects/{h.ProjectId}/runs", RunHarness.Json, Ct);
        var audits = await h.WithDbAsync(db => db.AuditEntries.CountAsync(a => a.Action == "run.baseline", Ct));

        Assert.Equal(HttpStatusCode.OK, markFirst.StatusCode);
        Assert.True((await markSecond.Content.ReadFromJsonAsync<BaselineDto>(RunHarness.Json, Ct))!.IsBaseline);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(second, fromFirst!.Id);
        Assert.Equal([second], page!.Items.Where(r => r.IsBaseline).Select(r => r.Id));
        Assert.Equal(2, audits); // marking the baseline again changes nothing
    }

    [Fact]
    public async Task Only_a_completed_run_of_an_existing_scenario_can_be_the_baseline()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var agent = await h.RegisterAgentAsync();
        var completed = await CompletedRunAsync(h, agent);
        var queued = await h.StartRunAsync();
        (await h.User.PostAsync($"/api/runs/{queued.Id}/cancel", null, Ct)).EnsureSuccessStatusCode();

        var cancelled = await MarkAsync(h, queued.Id);
        var none = await h.User.GetAsync($"/api/runs/{completed}/baseline", Ct);
        (await h.User.DeleteAsync($"/api/scenarios/{h.ScenarioId}", Ct)).EnsureSuccessStatusCode();
        var detached = await MarkAsync(h, completed);

        Assert.Equal(HttpStatusCode.Conflict, cancelled.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, detached.StatusCode);
        Assert.Contains("deleted", await detached.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Deleting_scenarios_with_baselines_clears_them_and_keeps_the_runs()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var agent = await h.RegisterAgentAsync();
        var otherScenario = await h.CreateScenarioAsync();
        var first = await CompletedRunAsync(h, agent);
        var second = await CompletedRunAsync(h, agent, scenarioId: otherScenario);
        (await MarkAsync(h, first)).EnsureSuccessStatusCode();
        (await MarkAsync(h, second)).EnsureSuccessStatusCode();

        // Two detached runs must not collide in the unique baseline index (NULL scenario ids).
        var deleteFirst = await h.User.DeleteAsync($"/api/scenarios/{h.ScenarioId}", Ct);
        var deleteSecond = await h.User.DeleteAsync($"/api/scenarios/{otherScenario}", Ct);
        var runs = await h.WithDbAsync(db => db.Runs.IgnoreQueryFilters().Where(r => r.Id == first || r.Id == second).ToListAsync(Ct));

        Assert.Equal(HttpStatusCode.NoContent, deleteFirst.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, deleteSecond.StatusCode);
        Assert.Equal(2, runs.Count);
        Assert.All(runs, r => Assert.Equal((null, false), (r.ScenarioId, r.IsBaseline)));
    }

    [Fact]
    public async Task A_slower_step_shows_up_as_a_regression_overall_and_in_its_step()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var agent = await h.RegisterAgentAsync();
        var baseline = await CompletedRunAsync(h, agent);
        var slower = await CompletedRunAsync(h, agent, searchMs: 300);

        var comparison = await h.User.GetFromJsonAsync<ComparisonDto>($"/api/runs/{baseline}/compare/{slower}", RunHarness.Json, Ct);
        var reverse = await h.User.GetFromJsonAsync<ComparisonDto>($"/api/runs/{slower}/compare/{baseline}", RunHarness.Json, Ct);

        Assert.Equal((baseline, slower), (comparison!.Baseline.Id, comparison.Current.Id));
        Assert.True(comparison.SameScenario);
        Assert.True(comparison.HasRegression);
        var p95 = comparison.Overall.Single(c => c.Metric == "P95Ms");
        Assert.Equal((100.0, 300.0, 200.0, true), (p95.Baseline, p95.Current, p95.ChangePercent, p95.Regression));
        Assert.Equal(["List", "Search"], comparison.Steps.Select(s => s.Name));
        Assert.DoesNotContain(comparison.Steps[0].Changes!, c => c.Regression);
        Assert.True(comparison.Steps[1].Changes!.Single(c => c.Metric == "P95Ms").Regression);
        Assert.False(reverse!.HasRegression); // the other way round, it is an improvement
        Assert.True(reverse.Steps[1].Changes!.Single(c => c.Metric == "P95Ms").Improvement);
    }

    [Fact]
    public async Task Comparing_needs_two_ended_runs_of_the_caller()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var agent = await h.RegisterAgentAsync();
        var ended = await CompletedRunAsync(h, agent);
        var active = await h.StartRunAsync();
        var (stranger, _) = await h.Factory.LoginAsNewUserAsync();
        using var _stranger = stranger;

        var withActive = await h.User.GetAsync($"/api/runs/{ended}/compare/{active.Id}", Ct);
        var byStranger = await stranger.GetAsync($"/api/runs/{ended}/compare/{ended}", Ct);
        var strangerBaseline = await stranger.GetAsync($"/api/runs/{ended}/baseline", Ct);
        var strangerMark = await stranger.PostAsync($"/api/runs/{ended}/baseline", null, Ct);

        Assert.Equal(HttpStatusCode.Conflict, withActive.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, byStranger.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, strangerBaseline.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, strangerMark.StatusCode);
        Assert.False(await h.WithDbAsync(db => db.Runs.IgnoreQueryFilters().AnyAsync(r => r.IsBaseline, Ct)));
    }

    [Fact]
    public async Task The_trend_lists_the_completed_runs_of_the_scenario_oldest_first()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var agent = await h.RegisterAgentAsync();
        var first = await CompletedRunAsync(h, agent, listMs: 100, searchMs: 100);
        h.Clock.Advance(TimeSpan.FromMinutes(1));
        var second = await CompletedRunAsync(h, agent, listMs: 300, searchMs: 300);
        await CompletedRunAsync(h, agent, scenarioId: await h.CreateScenarioAsync()); // another scenario
        (await MarkAsync(h, first)).EnsureSuccessStatusCode();
        // As after late metrics: no summary, so it is computed again.
        await h.WithDbAsync(db => db.RunSummaries.IgnoreQueryFilters().Where(s => s.RunId == second).ExecuteDeleteAsync(Ct));
        h.Clock.Advance(TimeSpan.FromMinutes(1));
        var cancelled = await h.StartRunAsync();
        (await h.User.PostAsync($"/api/runs/{cancelled.Id}/cancel", null, Ct)).EnsureSuccessStatusCode();

        var trend = await h.User.GetFromJsonAsync<TrendDto[]>($"/api/scenarios/{h.ScenarioId}/trend", RunHarness.Json, Ct);

        Assert.Equal([first, second], trend!.Select(p => p.RunId));
        Assert.Equal([true, false], trend!.Select(p => p.IsBaseline));
        Assert.InRange(trend![0].P95Ms, 99, 102);
        Assert.InRange(trend[1].P95Ms, 297, 306);
        Assert.All(trend, p => Assert.Equal((20.0, 0.0, 10), (p.RequestsPerSecond, p.ErrorRatePercent, p.PeakVirtualUsers)));
    }

    [Fact]
    public async Task The_trend_of_another_users_scenario_is_not_found()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var (stranger, _) = await h.Factory.LoginAsNewUserAsync();
        using var _stranger = stranger;

        Assert.Empty((await h.User.GetFromJsonAsync<TrendDto[]>($"/api/scenarios/{h.ScenarioId}/trend", RunHarness.Json, Ct))!);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"/api/scenarios/{h.ScenarioId}/trend", Ct)).StatusCode);
    }

    private sealed record TrendDto(Guid RunId, bool IsBaseline, double P95Ms, double RequestsPerSecond, double ErrorRatePercent, int PeakVirtualUsers);

    private sealed record BaselineDto(Guid Id, bool IsBaseline);

    private sealed record PageDto(BaselineDto[] Items);

    private sealed record ChangeDto(string Metric, double Baseline, double Current, double? ChangePercent, bool Regression, bool Improvement);

    private sealed record StepDto(string Name, bool InBaseline, bool InCurrent, ChangeDto[]? Changes);

    private sealed record ComparedRunDto(Guid Id, string Status, string? Verdict, bool IsBaseline, long Requests);

    private sealed record ComparisonDto(ComparedRunDto Baseline, ComparedRunDto Current, bool SameScenario, bool HasRegression, ChangeDto[] Overall, StepDto[] Steps);
}
