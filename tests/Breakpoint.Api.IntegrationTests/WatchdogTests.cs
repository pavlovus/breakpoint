using Breakpoint.Api.IntegrationTests.Infrastructure;
using Breakpoint.Contracts.Agents;

namespace Breakpoint.Api.IntegrationTests;

/// <summary>No stuck runs (FR-05 AC5): each watchdog rule, with the clock moved by hand.</summary>
[Collection(RunHarness.Collection)]
public sealed class WatchdogTests(SqlServerFixture sql)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_unacknowledged_run_is_requeued_once_then_fails()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var silent = await h.RegisterAgentAsync();
        var alsoSilent = await h.RegisterAgentAsync();
        var run = await h.StartRunAsync();

        await silent.NextJobAsync();
        h.Clock.Advance(TimeSpan.FromSeconds(29));
        await h.SweepAsync();
        var stillAssigned = await h.GetRunAsync(run.Id);
        h.Clock.Advance(TimeSpan.FromSeconds(2));
        await h.SweepAsync();
        var requeued = await h.GetRunAsync(run.Id);
        var secondJob = await alsoSilent.NextJobAsync();
        h.Clock.Advance(TimeSpan.FromSeconds(31));
        var stillActive = await h.SweepAsync();
        var failed = await h.GetRunAsync(run.Id);

        Assert.Equal("Assigned", stillAssigned.Status);
        Assert.Equal("Queued", requeued.Status);
        Assert.Equal(run.Id, secondJob?.RunId);
        Assert.Equal(0, stillActive);
        Assert.Equal(("Failed", "AgentDidNotStart"), (failed.Status, failed.FailureReason));
        // The first agent waking up late cannot start it any more.
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await silent.StartedAsync(run.Id)).StatusCode);
    }

    [Fact]
    public async Task An_unacknowledged_run_that_was_cancelled_meanwhile_ends_cancelled()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var agent = await h.RegisterAgentAsync();
        var run = await h.StartRunAsync();
        await agent.NextJobAsync();
        (await h.User.PostAsync($"/api/runs/{run.Id}/cancel", null, Ct)).EnsureSuccessStatusCode();

        h.Clock.Advance(TimeSpan.FromSeconds(31));
        await h.SweepAsync();

        Assert.Equal("Cancelled", (await h.GetRunAsync(run.Id)).Status);
    }

    [Fact]
    public async Task A_running_run_without_metrics_is_lost()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var agent = await h.RegisterAgentAsync();
        var run = await h.StartRunAsync();
        await agent.NextJobAsync();
        await agent.StartedAsync(run.Id);

        h.Clock.Advance(TimeSpan.FromSeconds(10));
        (await agent.MetricsAsync(run.Id, 0, RunHarness.Second(0))).EnsureSuccessStatusCode();
        h.Clock.Advance(TimeSpan.FromSeconds(14));
        await h.SweepAsync();
        var alive = await h.GetRunAsync(run.Id);
        h.Clock.Advance(TimeSpan.FromSeconds(2));
        await h.SweepAsync();
        var lost = await h.GetRunAsync(run.Id);
        var late = await agent.ContinueAsync(await agent.MetricsAsync(run.Id, 1, RunHarness.Second(1)));

        Assert.Equal("Running", alive.Status);
        Assert.Equal(("Failed", "AgentLost"), (lost.Status, lost.FailureReason));
        Assert.False(late); // a late agent is told to stop
    }

    [Fact]
    public async Task A_run_far_beyond_its_planned_duration_times_out()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var agent = await h.RegisterAgentAsync();
        var run = await h.StartRunAsync();
        await agent.NextJobAsync();
        await agent.StartedAsync(run.Id);

        // Planned 30 s + 120 s grace; metrics keep arriving the whole time.
        for (var second = 0; second < 151; second += 10)
        {
            h.Clock.Advance(TimeSpan.FromSeconds(10));
            (await agent.MetricsAsync(run.Id, second, RunHarness.Second(Math.Min(second, 200)))).EnsureSuccessStatusCode();
            await h.SweepAsync();
        }

        var ended = await h.GetRunAsync(run.Id);
        var go = await agent.ContinueAsync(await agent.MetricsAsync(run.Id, 999, RunHarness.Second(200)));
        (await agent.FinishedAsync(run.Id, RunEndReason.Cancelled)).EnsureSuccessStatusCode();

        Assert.Equal("TimedOut", ended.Status);
        Assert.False(go);
        Assert.Equal("TimedOut", (await h.GetRunAsync(run.Id)).Status);
    }

    [Fact]
    public async Task A_run_nobody_picks_up_times_out_after_thirty_minutes()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var run = await h.StartRunAsync();

        h.Clock.Advance(TimeSpan.FromMinutes(29));
        await h.SweepAsync();
        var waiting = await h.GetRunAsync(run.Id);
        h.Clock.Advance(TimeSpan.FromMinutes(2));
        await h.SweepAsync();
        var agent = await h.RegisterAgentAsync();

        Assert.Equal("Queued", waiting.Status);
        Assert.Equal("TimedOut", (await h.GetRunAsync(run.Id)).Status);
        Assert.Null(await agent.NextJobAsync()); // an agent coming back later never starts stale load
    }

    [Fact]
    public async Task The_background_watchdog_sweeps_on_its_own_while_runs_are_active()
    {
        await using var h = await RunHarness.StartAsync(sql, new Dictionary<string, string?>
        {
            ["Runs:WatchdogEnabled"] = "true",
            ["Runs:WatchdogIntervalSeconds"] = "1",
        });
        var agent = await h.RegisterAgentAsync();
        var run = await h.StartRunAsync();
        await agent.NextJobAsync();
        await agent.StartedAsync(run.Id);

        h.Clock.Advance(TimeSpan.FromSeconds(20));
        var deadline = DateTime.UtcNow.AddSeconds(15);
        RunHarness.RunDto current;
        do
        {
            await Task.Delay(200, Ct);
            current = await h.GetRunAsync(run.Id);
        }
        while (current.Status == "Running" && DateTime.UtcNow < deadline);

        Assert.Equal(("Failed", "AgentLost"), (current.Status, current.FailureReason));
    }
}
