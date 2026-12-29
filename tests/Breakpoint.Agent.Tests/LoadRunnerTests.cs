using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Breakpoint.Agent.Tests.Infrastructure;
using Breakpoint.Contracts;
using Breakpoint.Contracts.Agents;
using Breakpoint.Contracts.Scenarios;
using Breakpoint.Engine.Execution;
using Breakpoint.Engine.Safety;

namespace Breakpoint.Agent.Tests;

/// <summary>The engine against a real local HTTP server (§18 "Agent vs test server").</summary>
public sealed class LoadRunnerTests : IAsyncLifetime
{
    private static readonly LoadRunner Runner = new(AddressGuard.PublicOrLoopback);
    private static readonly SafetyLimits Caps = SafetyLimits.Default;
    private TestTargetServer _server = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _server = await TestTargetServer.StartAsync();

    public async ValueTask DisposeAsync() => await _server.DisposeAsync();

    private static ScenarioDefinition Scenario(
        string path, int virtualUsers, int seconds, int timeoutSeconds = 10, int thinkTimeMs = 0, int? expectedStatus = null) => new()
        {
            Steps = [new ScenarioStep { Name = "step", Method = "GET", Path = path, ThinkTimeMs = thinkTimeMs, ExpectedStatus = expectedStatus }],
            // Reach the target within the first second, then hold.
            Stages = [new LoadStage(1, virtualUsers), new LoadStage(Math.Max(1, seconds - 1), virtualUsers)],
            RequestTimeoutSeconds = timeoutSeconds,
        };

    [Fact]
    public async Task Measured_latency_is_accurate_against_a_100_ms_server_at_50_virtual_users()
    {
        // §5: p50 within 100–110 ms. The cap is raised so the rate limiter doesn't shape this test (50 VUs ≈ 500 rps).
        var sink = new CollectingSink();

        var result = await Runner.RunAsync(_server.Origin, Scenario("/delay/100", 50, 5), Caps with { MaxRequestsPerSecond = 2_000 }, sink, Ct);

        Assert.Equal(RunEndReason.Completed, result.Reason);
        var histogram = sink.MergedHistogram();
        Assert.True(histogram.TotalCount > 1_000, $"only {histogram.TotalCount} requests");
        Assert.InRange(histogram.ValueAtPercentile(50), 100_000, 110_000);
        Assert.Equal(sink.Sum(r => r.Requests), sink.Sum(r => r.Successes));
        Assert.Equal(sink.Sum(r => r.Requests), sink.Rows.Sum(r => r.StatusCodes.GetValueOrDefault(200)));
    }

    [Fact]
    public async Task Every_second_reports_all_steps_with_consecutive_indexes()
    {
        var sink = new CollectingSink();
        var scenario = Scenario("/fast", 2, 3, thinkTimeMs: 50) with
        {
            Steps = [new ScenarioStep { Name = "a", Path = "/a", ThinkTimeMs = 50 }, new ScenarioStep { Name = "b", Path = "/b", ThinkTimeMs = 50 }],
        };

        await Runner.RunAsync(_server.Origin, scenario, Caps, sink, Ct);

        var seconds = sink.Seconds.ToArray();
        Assert.InRange(seconds.Length, 3, 4); // 3 whole seconds + possibly a last partial one
        for (var i = 0; i < seconds.Length; i++)
        {
            Assert.Equal([0, 1], seconds[i].Select(r => r.StepIndex));
            Assert.All(seconds[i], r => Assert.Equal(i, r.Second));
        }

        Assert.True(sink.Rows.Where(r => r.StepIndex == 1).Sum(r => r.Requests) > 10);
    }

    [Fact]
    public async Task A_slow_answer_is_counted_as_a_timeout_with_its_waiting_time()
    {
        var sink = new CollectingSink();

        await Runner.RunAsync(_server.Origin, Scenario("/delay/5000", 1, 3, timeoutSeconds: 1), Caps, sink, Ct);

        Assert.InRange(sink.Sum(r => r.Timeouts), 2, 3);
        Assert.Equal(0, sink.Sum(r => r.Successes));
        // The timeout is armed just before the latency clock starts and timers tick in milliseconds: slightly under 1 s is right.
        Assert.InRange(sink.MergedHistogram().ValueAtPercentile(50), 990_000, 1_200_000);
    }

    [Fact]
    public async Task A_refused_connection_is_a_connection_error_without_latency()
    {
        var sink = new CollectingSink();
        var closedPort = GetFreePort();

        var result = await Runner.RunAsync(
            new Uri($"http://127.0.0.1:{closedPort}/"), Scenario("/", 1, 2, thinkTimeMs: 100), Caps, sink, Ct);

        Assert.Equal(RunEndReason.Completed, result.Reason);
        Assert.True(sink.Sum(r => r.ConnectionErrors) > 3);
        Assert.Equal(sink.Sum(r => r.Requests), sink.Sum(r => r.ConnectionErrors));
        Assert.Equal(0, sink.MergedHistogram().TotalCount);
    }

    [Fact]
    public async Task Unexpected_status_codes_are_http_errors_by_code()
    {
        var sink = new CollectingSink();

        await Runner.RunAsync(_server.Origin, Scenario("/status/503", 2, 2, thinkTimeMs: 50), Caps, sink, Ct);

        Assert.True(sink.Sum(r => r.HttpErrors) > 5);
        Assert.Equal(sink.Sum(r => r.Requests), sink.Sum(r => r.HttpErrors));
        Assert.Equal(sink.Sum(r => r.Requests), sink.Rows.Sum(r => r.StatusCodes.GetValueOrDefault(503)));
    }

    [Fact]
    public async Task An_explicit_expected_status_turns_other_2xx_into_errors()
    {
        var sink = new CollectingSink();

        await Runner.RunAsync(_server.Origin, Scenario("/fast", 1, 2, thinkTimeMs: 100, expectedStatus: 201), Caps, sink, Ct);

        Assert.Equal(0, sink.Sum(r => r.Successes));
        Assert.Equal(sink.Sum(r => r.Requests), sink.Sum(r => r.HttpErrors));
    }

    [Fact]
    public async Task Redirects_are_never_followed()
    {
        var sink = new CollectingSink();

        await Runner.RunAsync(_server.Origin, Scenario("/redirect", 1, 2, thinkTimeMs: 100), Caps, sink, Ct);

        Assert.True(sink.Sum(r => r.Successes) > 3); // 3xx counts as success when no status is set
        Assert.Equal(sink.Sum(r => r.Requests), sink.Rows.Sum(r => r.StatusCodes.GetValueOrDefault(302)));
        Assert.Equal(0, _server.Count("/landing"));
    }

    [Fact]
    public async Task Bodies_above_one_megabyte_are_cut_and_flagged()
    {
        var sink = new CollectingSink();
        var scenario = Scenario("/big/2000000", 1, 2, thinkTimeMs: 200) with
        {
            Steps =
            [
                new ScenarioStep { Name = "too big", Path = "/big/2000000", ThinkTimeMs = 200 },
                new ScenarioStep { Name = "exactly the cap", Path = $"/big/{LoadRunner.MaxBodyBytes}", ThinkTimeMs = 200 },
            ],
        };

        await Runner.RunAsync(_server.Origin, scenario, Caps, sink, Ct);

        var tooBig = sink.Rows.Where(r => r.StepIndex == 0).ToArray();
        var atCap = sink.Rows.Where(r => r.StepIndex == 1).ToArray();
        Assert.True(tooBig.Sum(r => r.BodyTooLarge) > 0);
        Assert.Equal(tooBig.Sum(r => r.Requests), tooBig.Sum(r => r.BodyTooLarge));
        Assert.True(atCap.Sum(r => r.Successes) > 0);
        Assert.Equal(0, atCap.Sum(r => r.BodyTooLarge));
    }

    [Fact]
    public async Task The_requests_per_second_cap_is_never_exceeded()
    {
        // 20 VUs against an instant endpoint would send thousands of requests per second.
        const int cap = 50;
        var sink = new CollectingSink();
        var started = Stopwatch.GetTimestamp();

        await Runner.RunAsync(_server.Origin, Scenario("/fast", 20, 3), Caps with { MaxRequestsPerSecond = cap }, sink, Ct);

        var elapsedSeconds = Stopwatch.GetElapsedTime(started).TotalSeconds;
        var arrivals = _server.Requests.Select(r => r.Timestamp).Order().ToArray();
        Assert.InRange(arrivals.Length, cap * 2, (int)Math.Ceiling(cap * elapsedSeconds) + 1);
        for (var i = 0; i + cap + 1 < arrivals.Length; i++)
        {
            // At most cap + 1 requests start in any second, so these take 1020 ms; arrivals jitter on a busy machine.
            var span = Stopwatch.GetElapsedTime(arrivals[i], arrivals[i + cap + 1]);
            Assert.True(span >= TimeSpan.FromMilliseconds(900), $"{cap + 2} requests arrived within {span.TotalMilliseconds} ms");
        }
    }

    [Fact]
    public async Task Cancelling_stops_all_virtual_users_promptly()
    {
        var sink = new CollectingSink();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cancel.CancelAfter(TimeSpan.FromSeconds(1));
        var started = Stopwatch.GetTimestamp();

        var result = await Runner.RunAsync(_server.Origin, Scenario("/delay/50", 10, 60), Caps, sink, cancel.Token);

        Assert.Equal(RunEndReason.Cancelled, result.Reason);
        Assert.True(Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(3));
        // Requests cancelled while on the wire may still reach the server just after the runner returned.
        await Task.Delay(500, Ct);
        var countAtEnd = _server.Requests.Count;
        await Task.Delay(500, Ct);
        Assert.Equal(countAtEnd, _server.Requests.Count);
    }

    [Fact]
    public async Task Ramp_down_stops_virtual_users_gracefully()
    {
        var sink = new CollectingSink();
        var scenario = Scenario("/delay/20", 6, 2) with { Stages = [new LoadStage(1, 6), new LoadStage(1, 6), new LoadStage(2, 0)] };

        var result = await Runner.RunAsync(_server.Origin, scenario, Caps, sink, Ct);

        Assert.Equal(RunEndReason.Completed, result.Reason);
        var active = sink.Seconds.Select(s => s[0].ActiveVirtualUsers).ToArray();
        Assert.Equal(6, active.Max());
        Assert.True(active[3] <= 3, $"active VUs per second: {string.Join(", ", active)}");
        Assert.Equal(0, sink.Sum(r => r.ConnectionErrors + r.Timeouts + r.HttpErrors));
    }

    [Fact]
    public async Task A_target_that_resolves_to_a_blocked_address_fails_the_run_without_traffic()
    {
        var sink = new CollectingSink();
        var publicOnly = new LoadRunner(AddressGuard.PublicOnly);

        var result = await publicOnly.RunAsync(_server.Origin, Scenario("/fast", 5, 5), Caps, sink, Ct);

        Assert.Equal(RunEndReason.Failed, result.Reason);
        Assert.Contains("not a public address", result.Error, StringComparison.Ordinal);
        Assert.Empty(_server.Requests);
        Assert.Equal(0, sink.Sum(r => r.Requests));
    }

    [Theory]
    [InlineData(201, 600, "stages[0].targetVirtualUsers")] // more VUs than this agent allows
    [InlineData(10, 601, "stages")]                         // longer than allowed
    public async Task A_scenario_above_the_agents_caps_is_refused_before_any_request(int virtualUsers, int seconds, string key)
    {
        var result = await Runner.RunAsync(_server.Origin, Scenario("/fast", virtualUsers, seconds), Caps, new CollectingSink(), Ct);

        Assert.Equal(RunEndReason.Failed, result.Reason);
        Assert.Contains(key, result.Error, StringComparison.Ordinal);
        Assert.Empty(_server.Requests);
    }

    [Theory]
    [InlineData("https://example.com/path")]
    [InlineData("ftp://example.com/")]
    [InlineData("https://user:secret@example.com/")]
    public async Task Only_a_bare_origin_is_accepted(string origin)
    {
        var result = await Runner.RunAsync(new Uri(origin), Scenario("/", 1, 1), Caps, new CollectingSink(), Ct);

        Assert.Equal(RunEndReason.Failed, result.Reason);
    }

    private static int GetFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
