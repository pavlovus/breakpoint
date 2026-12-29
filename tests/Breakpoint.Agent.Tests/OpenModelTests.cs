using System.Diagnostics;
using Breakpoint.Agent.Tests.Infrastructure;
using Breakpoint.Contracts;
using Breakpoint.Contracts.Agents;
using Breakpoint.Contracts.Scenarios;
using Breakpoint.Engine.Execution;
using Breakpoint.Engine.Safety;

namespace Breakpoint.Agent.Tests;

/// <summary>F-19 (ADR-051): arrivals follow the plan whatever the target does, and waiting counts as latency.</summary>
public sealed class OpenModelTests : IAsyncLifetime
{
    private static readonly LoadRunner Runner = new(AddressGuard.PublicOrLoopback);
    private TestTargetServer _server = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _server = await TestTargetServer.StartAsync();

    public async ValueTask DisposeAsync() => await _server.DisposeAsync();

    /// <summary>Ramps to the rate within 1 s, then holds it.</summary>
    private static ScenarioDefinition Scenario(int arrivalsPerSecond, int holdSeconds, params ScenarioStep[] steps) => new()
    {
        LoadModel = LoadModel.Open,
        Steps = steps,
        Stages = [new LoadStage(1, 0, arrivalsPerSecond), new LoadStage(holdSeconds, 0, arrivalsPerSecond)],
    };

    private static ScenarioStep Get(string path, int thinkTimeMs = 0) => new() { Name = path, Path = path, ThinkTimeMs = thinkTimeMs };

    [Fact]
    public async Task Arrivals_keep_the_planned_rate_while_the_target_is_slow()
    {
        var sink = new CollectingSink();

        var result = await Runner.RunAsync(_server.Origin, Scenario(20, 3, Get("/delay/500")), SafetyLimits.Default, sink, Ct);

        Assert.Equal((RunEndReason.Completed, null), (result.Reason, result.Error));
        // 10 in the ramp + 60; a closed model with the ~10 users in progress would depend on the answers instead.
        Assert.InRange(_server.Requests.Count, 67, 70);
        var arrivals = _server.Requests.Select(r => r.Timestamp).Order().ToArray();
        var hold = Stopwatch.GetElapsedTime(arrivals[10], arrivals[^1]).TotalSeconds;
        Assert.InRange((arrivals.Length - 11) / hold, 19, 21);
        // Nobody waited, so the numbers are the target's own.
        Assert.InRange(sink.MergedHistogram().ValueAtPercentile(50), 500_000, 530_000);
        Assert.InRange(sink.Rows.Max(r => r.ActiveVirtualUsers), 8, 13);
    }

    [Fact]
    public async Task Waiting_for_a_free_virtual_user_counts_as_latency()
    {
        // 2 users × 5 answers/s = 10/s, but 20/s arrive: after 4 s the queue is ~2 s long.
        var sink = new CollectingSink();

        await Runner.RunAsync(_server.Origin, Scenario(20, 3, Get("/delay/200")), SafetyLimits.Default with { MaxVirtualUsers = 2 }, sink, Ct);

        Assert.All(sink.Rows, r => Assert.InRange(r.ActiveVirtualUsers, 0, 2));
        Assert.InRange(sink.Sum(r => r.Requests), 28, 40);
        var last = sink.Rows.Where(r => r.Second == 3).Select(r => Engine.Metrics.LatencyHistogram.Decode(r.Histogram)).Single();
        Assert.InRange(last.ValueAtPercentile(50), 1_200_000, 2_500_000); // a closed model would say 200 ms
    }

    [Fact]
    public async Task Every_arrival_runs_the_steps_once_and_only_its_first_request_can_include_a_wait()
    {
        var sink = new CollectingSink();
        // The last pause is not taken: with it, 10 users/s × 2 s would need 20 virtual users.
        var scenario = Scenario(10, 2, Get("/delay/50", thinkTimeMs: 100), Get("/second", thinkTimeMs: 2_000));

        await Runner.RunAsync(_server.Origin, scenario, SafetyLimits.Default with { MaxVirtualUsers = 5 }, sink, Ct);

        var first = _server.Count("/delay/50");
        Assert.InRange(first, 22, 25);
        Assert.InRange(_server.Count("/second"), first - 4, first);
        Assert.All(sink.Rows, r => Assert.InRange(r.ActiveVirtualUsers, 0, 5));
    }

    [Fact]
    public async Task A_run_goes_on_until_its_planned_end_when_no_more_users_arrive()
    {
        var sink = new CollectingSink();
        var scenario = Scenario(5, 1, Get("/fast")) with { Stages = [new LoadStage(1, 0, 5), new LoadStage(1, 0, 0), new LoadStage(1, 0, 0)] };
        var started = Stopwatch.GetTimestamp();

        var result = await Runner.RunAsync(_server.Origin, scenario, SafetyLimits.Default, sink, Ct);

        Assert.Equal(RunEndReason.Completed, result.Reason);
        Assert.InRange(Stopwatch.GetElapsedTime(started).TotalSeconds, 2.95, 4);
        Assert.Equal(5, _server.Requests.Count);
    }

    [Fact]
    public async Task Cancelling_stops_the_arrivals_even_while_all_users_are_busy()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cancel.CancelAfter(TimeSpan.FromSeconds(1.5));
        var started = Stopwatch.GetTimestamp();

        var result = await Runner.RunAsync(
            _server.Origin, Scenario(20, 60, Get("/delay/5000")), SafetyLimits.Default with { MaxVirtualUsers = 3 }, new CollectingSink(), cancel.Token);

        Assert.Equal(RunEndReason.Cancelled, result.Reason);
        Assert.True(Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(3));
        Assert.Equal(3, _server.Requests.Count);
    }

    [Fact]
    public async Task A_planned_rate_above_the_agents_cap_is_refused_before_any_request()
    {
        var result = await Runner.RunAsync(_server.Origin, Scenario(151, 5, Get("/a"), Get("/b")), SafetyLimits.Default, new CollectingSink(), Ct);

        Assert.Equal(RunEndReason.Failed, result.Reason);
        Assert.Contains("targetArrivalsPerSecond", result.Error, StringComparison.Ordinal);
        Assert.Empty(_server.Requests);
    }
}
