using System.Diagnostics;
using System.Text.Json;
using Breakpoint.Agent.Tests.Infrastructure;
using Breakpoint.Contracts;
using Breakpoint.Contracts.Agents;
using Breakpoint.Contracts.Scenarios;
using Breakpoint.Engine.Execution;
using Breakpoint.Engine.Safety;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Breakpoint.Agent.Tests;

/// <summary>The agent's run protocol against a scripted control plane and a local target.</summary>
public sealed class RunExecutorTests : IAsyncLifetime
{
    private static readonly Guid AgentId = Guid.NewGuid();
    private TestTargetServer _target = null!;
    private FakeControlPlane _controlPlane = null!;
    private string _stateFile = null!;
    private readonly ServiceProvider _meters = new ServiceCollection().AddMetrics().BuildServiceProvider();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _target = await TestTargetServer.StartAsync();
        _controlPlane = await FakeControlPlane.StartAsync();
        _stateFile = Path.Combine(Path.GetTempPath(), $"bp-agent-state-{Guid.NewGuid():N}");
    }

    public async ValueTask DisposeAsync()
    {
        await _meters.DisposeAsync();
        await _controlPlane.DisposeAsync();
        await _target.DisposeAsync();
        File.Delete(_stateFile);
    }

    private AgentOptions Options(int unreachableSeconds = 20, int finalDeliverySeconds = 30) => new()
    {
        ControlPlaneUrl = _controlPlane.Url,
        Id = AgentId,
        Secret = "s3cret",
        ControlPlaneUnreachableSeconds = unreachableSeconds,
        FinalDeliverySeconds = finalDeliverySeconds,
        AllowLoopbackTargets = true,
        StateFilePath = _stateFile,
    };

    private (RunExecutor Executor, ControlPlaneClient Client, AgentStatus Status) Create(AgentOptions options, SafetyLimits? localCaps = null)
    {
        var http = new HttpClient();
        ControlPlaneClient.Configure(http, options);
        var client = new ControlPlaneClient(http);
        var status = new AgentStatus(options);
        var executor = new RunExecutor(
            client,
            new LoadRunner(AddressGuard.PublicOrLoopback),
            status,
            new AgentTelemetry(_meters.GetRequiredService<System.Diagnostics.Metrics.IMeterFactory>()),
            Microsoft.Extensions.Options.Options.Create(options),
            Microsoft.Extensions.Options.Options.Create(localCaps ?? SafetyLimits.Default),
            TimeProvider.System,
            NullLogger<RunExecutor>.Instance);
        return (executor, client, status);
    }

    private AgentJob Job(int virtualUsers = 2, int seconds = 3) => new(
        Guid.NewGuid(),
        _target.Origin.GetLeftPart(UriPartial.Authority),
        new ScenarioDefinition
        {
            Steps = [new ScenarioStep { Name = "home", Path = "/delay/20" }],
            Stages = [new LoadStage(1, virtualUsers), new LoadStage(Math.Max(1, seconds - 1), virtualUsers)],
        },
        SafetyLimits.Default);

    [Fact]
    public async Task A_run_streams_every_second_with_consecutive_sequences_and_reports_completion()
    {
        var (executor, _, _) = Create(Options());

        await executor.ExecuteAsync(Job(), Ct);

        var batches = _controlPlane.Batches.ToArray();
        Assert.Equal(Enumerable.Range(0, batches.Length).Select(i => (long)i), batches.Select(b => b.Sequence));
        var seconds = batches.SelectMany(b => b.Seconds).Select(s => s.Second).ToArray();
        Assert.Equal(Enumerable.Range(0, seconds.Length), seconds);
        Assert.InRange(seconds.Length, 3, 4);
        Assert.True(batches.SelectMany(b => b.Seconds).Sum(s => s.Successes) > 20);
        var finished = Assert.Single(_controlPlane.Finished);
        Assert.Equal(RunEndReason.Completed, finished.Reason);
        Assert.All(_controlPlane.AuthorizationHeaders, h => Assert.Equal($"Agent {AgentId}.s3cret", h));
    }

    [Fact]
    public async Task Continue_false_stops_the_run_within_a_batch_and_reports_cancelled()
    {
        _controlPlane.OnMetrics = (call, _) => Results.Ok(new ContinueResponse(call < 2));
        var (executor, _, _) = Create(Options());
        var started = Stopwatch.GetTimestamp();

        await executor.ExecuteAsync(Job(seconds: 60), Ct);

        Assert.True(Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(5));
        Assert.Equal(RunEndReason.Cancelled, Assert.Single(_controlPlane.Finished).Reason);
    }

    [Fact]
    public async Task A_failed_post_is_retried_with_the_same_sequence_and_data()
    {
        _controlPlane.OnMetrics = (call, _) => call == 1
            ? Results.StatusCode(StatusCodes.Status503ServiceUnavailable)
            : Results.Ok(new ContinueResponse(true));
        var (executor, _, _) = Create(Options());

        await executor.ExecuteAsync(Job(), Ct);

        var batches = _controlPlane.Batches.ToArray();
        Assert.Equal(0, batches[0].Sequence);
        Assert.Equal(0, batches[1].Sequence);
        Assert.Equal(JsonSerializer.Serialize(batches[0].Seconds), JsonSerializer.Serialize(batches[1].Seconds));
        Assert.Equal(1, batches[2].Sequence);
        Assert.Equal(RunEndReason.Completed, Assert.Single(_controlPlane.Finished).Reason);
    }

    [Fact]
    public async Task An_unreachable_control_plane_makes_the_agent_stop_the_run()
    {
        _controlPlane.OnMetrics = (_, _) => Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        var (executor, _, _) = Create(Options(unreachableSeconds: 2, finalDeliverySeconds: 2));
        var started = Stopwatch.GetTimestamp();

        await executor.ExecuteAsync(Job(seconds: 60), Ct);

        Assert.True(Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(10));
        var requestsAtEnd = _target.Requests.Count;
        await Task.Delay(500, Ct);
        Assert.Equal(requestsAtEnd, _target.Requests.Count);
        var finished = Assert.Single(_controlPlane.Finished);
        Assert.Equal(RunEndReason.Failed, finished.Reason);
        Assert.Contains("unreachable", finished.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_rejected_agent_key_stops_the_run_at_once()
    {
        _controlPlane.OnMetrics = (_, _) => Results.Unauthorized();
        var (executor, _, _) = Create(Options());
        var started = Stopwatch.GetTimestamp();

        await executor.ExecuteAsync(Job(seconds: 60), Ct);

        Assert.True(Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(5));
        Assert.Single(_controlPlane.Batches);
    }

    [Fact]
    public async Task A_run_cancelled_before_it_started_sends_no_traffic()
    {
        _controlPlane.StartedContinue = false;
        var (executor, _, _) = Create(Options());

        await executor.ExecuteAsync(Job(), Ct);

        Assert.Empty(_target.Requests);
        Assert.Equal(RunEndReason.Cancelled, Assert.Single(_controlPlane.Finished).Reason);
    }

    [Fact]
    public async Task The_agents_own_caps_win_over_the_jobs_caps()
    {
        var (executor, _, _) = Create(Options(), localCaps: SafetyLimits.Default with { MaxVirtualUsers = 5 });

        await executor.ExecuteAsync(Job(virtualUsers: 50) with { Caps = SafetyLimits.Default with { MaxVirtualUsers = 500 } }, Ct);

        Assert.Empty(_target.Requests);
        var finished = Assert.Single(_controlPlane.Finished);
        Assert.Equal(RunEndReason.Failed, finished.Reason);
        Assert.Contains("between 0 and 5", finished.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_job_with_an_invalid_origin_is_reported_as_failed()
    {
        var (executor, _, _) = Create(Options());

        await executor.ExecuteAsync(Job() with { Origin = "not a url" }, Ct);

        var finished = Assert.Single(_controlPlane.Finished);
        Assert.Equal(RunEndReason.Failed, finished.Reason);
        Assert.Contains("origin", finished.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_state_file_says_running_during_a_run_and_idle_after()
    {
        var (executor, _, status) = Create(Options());
        var job = Job(seconds: 2);

        var running = executor.ExecuteAsync(job, Ct);
        await Task.Delay(500, Ct);
        var during = await File.ReadAllTextAsync(_stateFile, Ct);
        var currentDuring = status.CurrentRunId;
        await running;

        Assert.Equal($"running {job.RunId}\n", during);
        Assert.Equal(job.RunId, currentDuring);
        Assert.Equal("idle\n", await File.ReadAllTextAsync(_stateFile, Ct));
        Assert.Null(status.CurrentRunId);
    }

    [Fact]
    public async Task Heartbeats_and_job_polling_reach_the_control_plane()
    {
        var (_, client, _) = Create(Options());

        await client.HeartbeatAsync(new HeartbeatRequest("1.0", 12.5, 80, 3, null), Ct);
        var none = await client.NextJobAsync(Ct);
        _controlPlane.Jobs.Enqueue(Job());
        var job = await client.NextJobAsync(Ct);

        Assert.Equal("1.0", Assert.Single(_controlPlane.Heartbeats).Version);
        Assert.Null(none);
        Assert.NotNull(job);
        Assert.Equal(2, job.Scenario.PeakVirtualUsers);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(4, 8)]
    [InlineData(6, 30)]
    [InlineData(50, 30)]
    public void Polling_backs_off_exponentially_up_to_30_seconds(int failures, int seconds) =>
        Assert.Equal(TimeSpan.FromSeconds(seconds), AgentWorker.Backoff(failures));

    [Fact]
    public void Configuration_is_validated()
    {
        var valid = Options();

        Assert.Empty(valid.Validate(isDevelopment: true));
        Assert.Contains(valid.Validate(isDevelopment: false), p => p.Contains("https", StringComparison.Ordinal));
        Assert.Contains(valid.Validate(isDevelopment: false), p => p.Contains("AllowLoopbackTargets", StringComparison.Ordinal));
        Assert.NotEmpty(new AgentOptions().Validate(isDevelopment: true));
    }

    [Fact]
    public void Saturation_needs_five_consecutive_seconds_above_85_percent()
    {
        var detector = new SaturationDetector();
        foreach (var cpu in new[] { 90, 90, 90, 90, 50, 90, 90, 90, 90.0 })
        {
            detector.Add(cpu);
        }

        Assert.False(detector.Saturated);
        detector.Add(86);
        Assert.True(detector.Saturated);
    }
}
