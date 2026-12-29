using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Breakpoint.Api.Data.Entities;
using Breakpoint.Api.Features.Ci;
using Breakpoint.Api.Features.Reports;
using Breakpoint.Api.IntegrationTests.Infrastructure;
using Breakpoint.Engine.Analysis;
using Microsoft.AspNetCore.Http;

namespace Breakpoint.Api.IntegrationTests;

/// <summary>
/// <c>scripts/perf-gate.sh</c> (FR-10 AC3) as a real process against a stand-in CI API on loopback. The stand-in
/// answers with the API's own response records and JSON settings, so the script is held to the real contract.
/// Needs bash, curl and jq, like the pipeline step that runs the script.
/// </summary>
public sealed class PerfGateScriptTests
{
    private const string Token = "bp_0123456789ab_abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQ";
    private static readonly Guid ScenarioId = Guid.Parse("0199e000-0000-7000-8000-000000000001");
    private static readonly Guid RunId = Guid.Parse("0199e000-0000-7000-8000-000000000002");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_passed_run_exits_0_with_its_summary_and_never_prints_the_token()
    {
        await using var api = await FakeCiApi.StartAsync();
        api.Polls.Enqueue((200, Run(RunStatus.Running)));
        api.Polls.Enqueue((200, Run(RunStatus.Completed, RunVerdict.Passed, Summary(passed: true))));

        var result = await RunScriptAsync(api, "3f2c1ab");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("status: Running", result.Output, StringComparison.Ordinal);
        Assert.Contains("Summary:  shop handled up to ~60 virtual users", result.Output, StringComparison.Ordinal);
        Assert.Contains("Check:    PASS P95LatencyMs = 120 (limit 500)", result.Output, StringComparison.Ordinal);
        Assert.Contains($"Report:   {api.Origin}/runs/{RunId}", result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain(Token, result.Output, StringComparison.Ordinal);
        var start = api.Requests.First();
        Assert.Equal(("POST", "/api/ci/runs", $"Bearer {Token}"), (start.Method, start.Path, start.Authorization));
        var body = JsonSerializer.Deserialize<StartCiRunRequest>(start.Body, Json)!;
        Assert.Equal((ScenarioId, "3f2c1ab"), (body.ScenarioId, body.Label));
        Assert.All(api.Requests, r => Assert.Equal($"Bearer {Token}", r.Authorization));
        Assert.DoesNotContain(api.Requests, r => r.Path.EndsWith("/cancel", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_breached_threshold_exits_1()
    {
        await using var api = await FakeCiApi.StartAsync();
        var summary = Summary(passed: false);
        api.Polls.Enqueue((200, Run(RunStatus.Completed, RunVerdict.Failed, summary with
        {
            Checks = [.. summary.Checks, new ReportCheck(ThresholdMetric.P95LatencyMs, 300, 0, false, 1, "Search", NoData: true)],
        })));

        var result = await RunScriptAsync(api);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Check:    FAIL P95LatencyMs = 1900 (limit 500)", result.Output, StringComparison.Ordinal);
        Assert.Contains("Check:    FAIL [Search] P95LatencyMs = no requests (limit 300)", result.Output, StringComparison.Ordinal);
        Assert.Contains("performance gate FAILED", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_run_that_ended_without_a_verdict_of_its_own_exits_2()
    {
        await using var api = await FakeCiApi.StartAsync();
        api.Polls.Enqueue((200, Run(RunStatus.Failed, RunVerdict.Inconclusive) with { FailureReason = RunFailureReason.AgentLost, Error = "No metrics for 15 s." }));

        var result = await RunScriptAsync(api);

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("Status:   Failed (AgentLost)", result.Output, StringComparison.Ordinal);
        Assert.Contains("Error:    No metrics for 15 s.", result.Output, StringComparison.Ordinal);
        Assert.Contains("INCONCLUSIVE", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_refused_start_exits_2_with_the_reason()
    {
        await using var api = await FakeCiApi.StartAsync();
        api.StartAnswer = (409, new { title = "Ownership re-check failed: file returned 404", status = 409 });

        var result = await RunScriptAsync(api);

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("the run was not started (HTTP 409): Ownership re-check failed: file returned 404", result.Output, StringComparison.Ordinal);
        Assert.Single(api.Requests);
    }

    [Fact]
    public async Task Transient_poll_errors_are_retried()
    {
        await using var api = await FakeCiApi.StartAsync();
        api.Polls.Enqueue((503, new { title = "Service Unavailable" }));
        api.Polls.Enqueue((429, new { title = "Too many requests" }));
        api.Polls.Enqueue((200, Run(RunStatus.Completed, RunVerdict.Passed, Summary(passed: true))));

        var result = await RunScriptAsync(api);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("poll answered HTTP 503; retrying", result.Output, StringComparison.Ordinal);
        Assert.Contains("poll answered HTTP 429; retrying", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_refused_poll_cancels_the_run_and_exits_2()
    {
        await using var api = await FakeCiApi.StartAsync();
        api.Polls.Enqueue((404, new { title = "Not Found", status = 404 }));

        var result = await RunScriptAsync(api);

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("polling failed (HTTP 404)", result.Output, StringComparison.Ordinal);
        Assert.Contains(api.Requests, r => r.Method == "POST" && r.Path == $"/api/ci/runs/{RunId}/cancel");
    }

    [Fact]
    public async Task Waiting_past_the_planned_end_cancels_the_run_and_exits_2()
    {
        await using var api = await FakeCiApi.StartAsync();
        api.PlannedDurationSeconds = 0;
        api.Polls.Enqueue((200, Run(RunStatus.Running)));

        var result = await RunScriptAsync(api, extraSeconds: 1);

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("no verdict 1s after the planned end (status: Running)", result.Output, StringComparison.Ordinal);
        Assert.Contains($"run {RunId} cancelled", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_run_no_agent_takes_is_cancelled_with_a_hint()
    {
        await using var api = await FakeCiApi.StartAsync();
        api.PlannedDurationSeconds = 0;

        var result = await RunScriptAsync(api, extraSeconds: 1);

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("no load agent took the run", result.Output, StringComparison.Ordinal);
        Assert.Contains($"run {RunId} cancelled", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_deadline_before_the_first_poll_still_gives_the_hint()
    {
        await using var api = await FakeCiApi.StartAsync();
        api.PlannedDurationSeconds = 0;

        // No time to poll: the status the script knows is the start answer's.
        var result = await RunScriptAsync(api, extraSeconds: 0);

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("(status: Queued)", result.Output, StringComparison.Ordinal);
        Assert.Contains("no load agent took the run", result.Output, StringComparison.Ordinal);
        Assert.Contains($"run {RunId} cancelled", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_scenario_id_that_is_not_a_guid_is_refused_before_any_call()
    {
        await using var api = await FakeCiApi.StartAsync();

        var result = await RunScriptAsync(api, scenarioId: "$(PerfGateScenarioId)");

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("the scenario id must be a GUID, got '$(PerfGateScenarioId)'", result.Output, StringComparison.Ordinal);
        Assert.Empty(api.Requests);
    }

    [Fact]
    public async Task A_cancelled_pipeline_step_cancels_the_run()
    {
        await using var api = await FakeCiApi.StartAsync();
        api.Polls.Enqueue((200, Run(RunStatus.Running)));

        // What Azure Pipelines does when someone cancels the job: SIGINT/SIGTERM to the step's process.
        var result = await RunScriptAsync(api, signalAfterFirstPoll: true);

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("interrupted", result.Output, StringComparison.Ordinal);
        Assert.Contains(api.Requests, r => r.Method == "POST" && r.Path == $"/api/ci/runs/{RunId}/cancel");
    }

    [Fact]
    public async Task Azure_pipelines_gets_its_error_annotation()
    {
        await using var api = await FakeCiApi.StartAsync();
        api.Polls.Enqueue((200, Run(RunStatus.Completed, RunVerdict.Failed, Summary(passed: false))));

        var result = await RunScriptAsync(api, azurePipelines: true);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("##vso[task.logissue type=error]performance gate FAILED", result.Output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, 0, "Baseline: PASS p95 was 110 ms, change 9.1 % (limit +15 %)")]
    [InlineData(false, 1, "Baseline: FAIL p95 was 110 ms, change 9.1 % (limit +15 %)")]
    public async Task A_regression_limit_decides_after_the_thresholds_passed(bool within, int exitCode, string line)
    {
        await using var api = await FakeCiApi.StartAsync();
        api.Polls.Enqueue((200, Run(RunStatus.Completed, RunVerdict.Passed, Summary(passed: true)) with
        {
            Baseline = new CiRunBaseline(Guid.NewGuid(), 110, 9.1, 15, within, ScenarioChanged: !within),
        }));

        var result = await RunScriptAsync(api, maxRegression: "15");

        Assert.Equal(exitCode, result.ExitCode);
        Assert.Contains(line, result.Output, StringComparison.Ordinal);
        Assert.Equal(!within, result.Output.Contains("edited after its baseline run", StringComparison.Ordinal));
        Assert.Contains(api.Requests, r => r.Method == "GET" && r.Query == "?maxP95RegressionPercent=15");
    }

    [Fact]
    public async Task Without_a_baseline_only_the_thresholds_count()
    {
        await using var api = await FakeCiApi.StartAsync();
        api.Polls.Enqueue((200, Run(RunStatus.Completed, RunVerdict.Passed, Summary(passed: true)) with
        {
            Baseline = new CiRunBaseline(null, null, null, 15, Passed: true, ScenarioChanged: false),
        }));

        var result = await RunScriptAsync(api, maxRegression: "15");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Baseline: none marked", result.Output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("15%", 2)]
    [InlineData("$(PerfGateMaxP95Regression)", 0)] // an undefined pipeline variable: the optional check is off
    public async Task A_malformed_limit_is_refused_and_an_undefined_one_ignored(string limit, int exitCode)
    {
        await using var api = await FakeCiApi.StartAsync();
        api.Polls.Enqueue((200, Run(RunStatus.Completed, RunVerdict.Passed, Summary(passed: true))));

        var result = await RunScriptAsync(api, maxRegression: limit);

        Assert.Equal(exitCode, result.ExitCode);
        Assert.Equal(exitCode == 2, api.Requests.IsEmpty);
        Assert.All(api.Requests, r => Assert.Equal(string.Empty, r.Query));
    }

    private static CiRunResponse Run(RunStatus status, RunVerdict? verdict = null, CiRunSummary? summary = null) => new(
        RunId, status, verdict, 120, "3f2c1ab", null, null, "unused", "unused", summary);

    private static CiRunSummary Summary(bool passed) => new(
        passed ? "shop handled up to ~60 virtual users (~120 req/s) with p95 under 500 ms." : "shop missed its thresholds.",
        12_000, 0.2, 100, 60, passed ? 120 : 1900, passed ? 180 : 2500,
        [new ReportCheck(ThresholdMetric.P95LatencyMs, 500, passed ? 120 : 1900, passed)]);

    private static async Task<(int ExitCode, string Output)> RunScriptAsync(
        FakeCiApi api, string? label = null, int extraSeconds = 30, bool signalAfterFirstPoll = false, bool azurePipelines = false, string? scenarioId = null,
        string? maxRegression = null)
    {
        var start = new ProcessStartInfo("bash") { RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(Path.Combine(RepositoryRoot(), "scripts", "perf-gate.sh"));
        start.ArgumentList.Add(scenarioId ?? ScenarioId.ToString());
        if (label is not null)
        {
            start.ArgumentList.Add(label);
        }

        start.Environment["BREAKPOINT_URL"] = api.Origin + "/";
        start.Environment["BREAKPOINT_CI_TOKEN"] = Token;
        start.Environment["PERF_GATE_POLL_SECONDS"] = "0.1";
        start.Environment["PERF_GATE_EXTRA_SECONDS"] = extraSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        start.Environment.Remove("TF_BUILD");
        start.Environment.Remove("PERF_GATE_MAX_P95_REGRESSION");
        if (maxRegression is not null)
        {
            start.Environment["PERF_GATE_MAX_P95_REGRESSION"] = maxRegression;
        }

        if (azurePipelines)
        {
            start.Environment["TF_BUILD"] = "True";
        }

        using var process = Process.Start(start)!;
        var output = new StringBuilder();
        process.OutputDataReceived += (_, e) => { lock (output) { output.AppendLine(e.Data); } };
        process.ErrorDataReceived += (_, e) => { lock (output) { output.AppendLine(e.Data); } };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        if (signalAfterFirstPoll)
        {
            while (!api.Requests.Any(r => r.Method == "GET"))
            {
                await Task.Delay(20, Ct);
            }

            using var kill = Process.Start("kill", ["-TERM", process.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)])!;
            await kill.WaitForExitAsync(Ct);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        await process.WaitForExitAsync(timeout.Token);
        process.WaitForExit(); // drains the redirected output
        lock (output)
        {
            return (process.ExitCode, output.ToString());
        }
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Breakpoint.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Repository root (Breakpoint.slnx) not found.");
    }

    /// <summary>Start → the run, polls → the queued answers in order (the last one repeats), cancel → 202.</summary>
    private sealed class FakeCiApi : IAsyncDisposable
    {
        private readonly FakeTargetServer _server;
        private (int Status, object Body)? _lastPoll;

        private FakeCiApi(FakeTargetServer server) => _server = server;

        public string Origin => _server.HttpOrigin;

        public ConcurrentQueue<(string Method, string Path, string? Authorization, string Body, string Query)> Requests { get; } = new();

        public ConcurrentQueue<(int Status, object Body)> Polls { get; } = new();

        public (int Status, object Body)? StartAnswer { get; set; }

        public int PlannedDurationSeconds { get; set; } = 120;

        public static async Task<FakeCiApi> StartAsync()
        {
            var api = new FakeCiApi(await FakeTargetServer.StartAsync());
            api._server.Handler = api.HandleAsync;
            return api;
        }

        private async Task HandleAsync(HttpContext context)
        {
            using var reader = new StreamReader(context.Request.Body);
            var body = await reader.ReadToEndAsync();
            var (method, path) = (context.Request.Method, context.Request.Path.Value!);
            Requests.Enqueue((method, path, context.Request.Headers.Authorization.ToString(), body, context.Request.QueryString.Value ?? string.Empty));

            var (status, answer) = (method, path) switch
            {
                ("POST", "/api/ci/runs") => StartAnswer ?? (202, Run(RunStatus.Queued) with { PlannedDurationSeconds = PlannedDurationSeconds }),
                ("GET", _) when path == $"/api/ci/runs/{RunId}" => NextPoll(),
                ("POST", _) when path == $"/api/ci/runs/{RunId}/cancel" => (202, (object)Run(RunStatus.Cancelled)),
                _ => (404, new { title = "Not Found" }),
            };
            if (answer is CiRunResponse run)
            {
                // Absolute URLs of this host, as the API builds them.
                answer = run with { StatusUrl = $"{Origin}/api/ci/runs/{RunId}", ReportUrl = $"{Origin}/runs/{RunId}" };
            }

            context.Response.StatusCode = status;
            context.Response.ContentType = status < 300 ? "application/json" : "application/problem+json";
            await context.Response.WriteAsync(JsonSerializer.Serialize(answer, answer.GetType(), Json));
        }

        private (int, object) NextPoll()
        {
            if (Polls.TryDequeue(out var next))
            {
                _lastPoll = next;
            }

            return _lastPoll ?? (200, Run(RunStatus.Queued));
        }

        public ValueTask DisposeAsync() => _server.DisposeAsync();
    }
}
