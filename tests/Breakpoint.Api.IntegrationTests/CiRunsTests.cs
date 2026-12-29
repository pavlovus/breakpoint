using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Breakpoint.Api.IntegrationTests.Infrastructure;
using Breakpoint.Contracts.Agents;
using Microsoft.EntityFrameworkCore;

namespace Breakpoint.Api.IntegrationTests;

/// <summary>
/// The CI API (FR-10 AC2, ADR-037): a token starts and polls runs of its own project only, with the same checks as
/// the UI; it is accepted nowhere else, and nothing else is accepted here.
/// </summary>
[Collection(RunHarness.Collection)]
public sealed class CiRunsTests(SqlServerFixture sql)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static HttpClient CiClient(RunHarness h, string token)
    {
        var client = h.Factory.CreateDefaultClient(new Uri("https://localhost"));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static async Task<(HttpClient Client, CiTokensTests.CreatedDto Token)> TokenAsync(RunHarness h, HttpClient? owner = null, Guid? projectId = null)
    {
        var token = await CiTokensTests.CreateAsync(owner ?? h.User, projectId ?? h.ProjectId);
        return (CiClient(h, token.Token), token);
    }

    private static Task<HttpResponseMessage> StartAsync(HttpClient ci, Guid scenarioId, string? label = null) =>
        ci.PostAsJsonAsync("/api/ci/runs", new { scenarioId, label }, Ct);

    private static async Task<CiRunDto> ReadAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<CiRunDto>(RunHarness.Json, Ct))!;

    private static async Task<CiRunDto> PollAsync(HttpClient ci, Guid runId)
    {
        var response = await ci.GetAsync($"/api/ci/runs/{runId}", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await ReadAsync(response);
    }

    /// <summary>The agent claims the run, reports 20 s of both steps at <paramref name="latencyMs"/> and finishes.</summary>
    private static async Task CompleteAsync(RunHarness.AgentClient agent, Guid runId, long latencyMs)
    {
        Assert.Equal(runId, (await agent.NextJobAsync())!.RunId);
        (await agent.StartedAsync(runId)).EnsureSuccessStatusCode();
        (await agent.MetricsAsync(runId, 0, [.. Enumerable.Range(0, 20).Select(s => RunHarness.Second(s, 10, latencyMs))])).EnsureSuccessStatusCode();
        (await agent.FinishedAsync(runId, RunEndReason.Completed)).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task A_pipeline_starts_a_run_and_polls_it_to_a_passed_verdict()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var (ci, token) = await TokenAsync(h);
        using var _ci = ci;
        var agent = await h.RegisterAgentAsync();

        // No cookie and no antiforgery header: a bearer scheme has no CSRF surface.
        var response = await StartAsync(ci, h.ScenarioId, "3f2c1ab");
        var started = await ReadAsync(response);
        var queued = await PollAsync(ci, started.RunId);
        await CompleteAsync(agent, started.RunId, latencyMs: 100);
        var ended = await PollAsync(ci, started.RunId);
        var inUi = await h.GetRunAsync(started.RunId);
        var (startedBy, audit, lastUsed) = await h.WithDbAsync(async db => (
            await db.Runs.IgnoreQueryFilters().Where(r => r.Id == started.RunId).Select(r => r.StartedByUserId).SingleAsync(Ct),
            await db.AuditEntries.SingleAsync(a => a.EntityId == started.RunId.ToString() && a.Action == "run.start", Ct),
            await db.CiTokens.IgnoreQueryFilters().Where(t => t.Id == token.CiToken.Id).Select(t => t.LastUsedAt).SingleAsync(Ct)));

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal(started.StatusUrl, response.Headers.Location!.ToString());
        Assert.Equal($"https://localhost/api/ci/runs/{started.RunId}", started.StatusUrl);
        Assert.Equal($"https://localhost/runs/{started.RunId}", started.ReportUrl);
        Assert.Equal(("Queued", 30, "3f2c1ab"), (started.Status, started.PlannedDurationSeconds, started.Label));
        Assert.Equal("Queued", queued.Status);
        Assert.Null(queued.Summary);
        Assert.Equal(("Completed", "Passed"), (ended.Status, ended.Verdict));
        Assert.Equal((400L, 100.0, 0.0), (ended.Summary!.Requests, ended.Summary.P95Ms, ended.Summary.ErrorRatePercent));
        Assert.True(Assert.Single(ended.Summary.Checks).Passed);
        Assert.Contains("handled up to", ended.Summary.Sentence, StringComparison.Ordinal);
        Assert.Equal(("CI", "Passed"), (inUi.Trigger, inUi.Verdict));
        Assert.Equal(h.UserAccount.Id, startedBy);
        Assert.Equal(("run.start", h.UserAccount.Id), (audit.Action, audit.UserId));
        Assert.Contains($"\"ciTokenId\":\"{token.CiToken.Id}\"", audit.Details, StringComparison.Ordinal);
        Assert.NotNull(lastUsed);
    }

    [Fact]
    public async Task A_breached_threshold_fails_and_a_cancelled_run_is_inconclusive()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var (ci, _) = await TokenAsync(h);
        using var _ci = ci;
        var agent = await h.RegisterAgentAsync();

        var slow = await ReadAsync(await StartAsync(ci, h.ScenarioId));
        await CompleteAsync(agent, slow.RunId, latencyMs: 1200);
        var failed = await PollAsync(ci, slow.RunId);
        var other = await ReadAsync(await StartAsync(ci, h.ScenarioId));
        (await h.User.PostAsync($"/api/runs/{other.RunId}/cancel", null, Ct)).EnsureSuccessStatusCode();
        var cancelled = await PollAsync(ci, other.RunId);

        Assert.Equal(("Completed", "Failed"), (failed.Status, failed.Verdict));
        var check = Assert.Single(failed.Summary!.Checks);
        Assert.Equal((500.0, 1200.0, false), (check.Limit, check.Measured, check.Passed));
        Assert.Equal(("Cancelled", "Inconclusive"), (cancelled.Status, cancelled.Verdict));
        Assert.Equal(0, cancelled.Summary!.Requests);
    }

    [Fact]
    public async Task A_token_reaches_only_its_own_project()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var run = await h.StartRunAsync();
        // The same owner's second project, with its own token and scenario.
        var secondProject = await TargetsTests.CreateProjectAsync(h.User);
        var secondTarget = await TargetsTests.CreateTargetAsync(h.User, secondProject, h.Site.HttpOrigin);
        var secondScenario = await h.User.PostAsJsonAsync($"/api/projects/{secondProject}/scenarios", new
        {
            name = "Other",
            targetId = secondTarget.Id,
            definition = new
            {
                steps = new object[] { new { name = "Home", method = "GET", path = "/" } },
                stages = new object[] { new { durationSeconds = 10, targetVirtualUsers = 1 } },
            },
        }, Ct);
        var secondScenarioId = (await secondScenario.Content.ReadFromJsonAsync<RunHarness.IdDto>(Ct))!.Id;
        var (firstCi, _) = await TokenAsync(h);
        var (secondCi, _) = await TokenAsync(h, projectId: secondProject);
        // Another user altogether.
        var (stranger, _) = await h.Factory.LoginAsNewUserAsync();
        var (strangerCi, _) = await TokenAsync(h, stranger, await TargetsTests.CreateProjectAsync(stranger));
        using var _1 = firstCi;
        using var _2 = secondCi;
        using var _3 = stranger;
        using var _4 = strangerCi;

        var otherProjectsScenario = await StartAsync(firstCi, secondScenarioId);
        var otherProjectsRun = await secondCi.GetAsync($"/api/ci/runs/{run.Id}", Ct);
        var strangersStart = await StartAsync(strangerCi, h.ScenarioId);
        var strangersRead = await strangerCi.GetAsync($"/api/ci/runs/{run.Id}", Ct);
        var ownRun = await firstCi.GetAsync($"/api/ci/runs/{run.Id}", Ct);

        Assert.Equal(HttpStatusCode.Created, secondScenario.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, otherProjectsScenario.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, otherProjectsRun.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, strangersStart.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, strangersRead.StatusCode);
        Assert.Equal(HttpStatusCode.OK, ownRun.StatusCode); // a UI run of the token's project is readable
        Assert.Equal(1, await h.WithDbAsync(db => db.Runs.IgnoreQueryFilters().CountAsync(Ct)));
    }

    [Fact]
    public async Task Missing_malformed_unknown_tampered_and_revoked_tokens_are_refused()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var (ci, token) = await TokenAsync(h);
        using var _ci = ci;
        var value = token.Token;
        var tampered = value[..^1] + (value[^1] == 'A' ? 'B' : 'A');
        var unknown = "bp_000000000000_" + value[16..];
        using var anonymous = h.Factory.CreateDefaultClient(new Uri("https://localhost"));

        var missing = await anonymous.PostAsJsonAsync("/api/ci/runs", new { scenarioId = h.ScenarioId }, Ct);
        var results = new List<HttpStatusCode>();
        foreach (var bad in new[] { "bp_nonsense", value.ToUpperInvariant(), unknown, tampered })
        {
            using var client = CiClient(h, bad);
            results.Add((await StartAsync(client, h.ScenarioId)).StatusCode);
        }

        using var agentScheme = h.Factory.CreateDefaultClient(new Uri("https://localhost"));
        agentScheme.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Agent", $"{Guid.NewGuid()}.{value}");
        var wrongScheme = await StartAsync(agentScheme, h.ScenarioId);
        var beforeRevoke = await ci.GetAsync($"/api/ci/runs/{Guid.NewGuid()}", Ct);
        (await h.User.DeleteAsync($"/api/ci-tokens/{token.CiToken.Id}", Ct)).EnsureSuccessStatusCode();
        var afterRevoke = await StartAsync(ci, h.ScenarioId);

        Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);
        Assert.Equal("Bearer", missing.Headers.WwwAuthenticate.ToString());
        Assert.All(results, status => Assert.Equal(HttpStatusCode.Unauthorized, status));
        Assert.Equal(HttpStatusCode.Unauthorized, wrongScheme.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, beforeRevoke.StatusCode); // the token worked until it was revoked
        Assert.Equal(HttpStatusCode.Unauthorized, afterRevoke.StatusCode);
        Assert.Equal(0, await h.WithDbAsync(db => db.Runs.IgnoreQueryFilters().CountAsync(Ct)));
    }

    [Fact]
    public async Task A_session_cookie_cannot_call_the_ci_api_and_a_token_cannot_call_anything_else()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var (ci, _) = await TokenAsync(h);
        using var _ci = ci;
        var run = await h.StartRunAsync();

        var cookieStart = await h.User.PostAsJsonAsync("/api/ci/runs", new { scenarioId = h.ScenarioId }, Ct);
        var cookieRead = await h.User.GetAsync($"/api/ci/runs/{run.Id}", Ct);
        var tokenOnUi = new[]
        {
            await ci.GetAsync("/api/projects", Ct),
            await ci.GetAsync($"/api/runs/{run.Id}", Ct),
            await ci.GetAsync($"/api/projects/{h.ProjectId}/ci-tokens", Ct),
            await ci.PostAsync($"/api/runs/{run.Id}/cancel", null, Ct),
            await ci.PostAsync("/api/agent/jobs/next", null, Ct),
        };

        Assert.Equal(HttpStatusCode.Unauthorized, cookieStart.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, cookieRead.StatusCode);
        // 401 before anything else runs: the UI and agent endpoints never even look at a bearer token.
        Assert.All(tokenOnUi, response => Assert.True(
            response.StatusCode == HttpStatusCode.Unauthorized, $"{response.RequestMessage!.RequestUri} → {response.StatusCode}"));
        Assert.Equal("Queued", (await h.GetRunAsync(run.Id)).Status);
    }

    [Fact]
    public async Task The_same_start_checks_apply_and_ci_runs_use_the_owners_daily_quota()
    {
        await using var h = await RunHarness.StartAsync(sql, new Dictionary<string, string?> { ["Safety:MaxRunsPerUserPerDay"] = "2" });
        var (ci, _) = await TokenAsync(h);
        using var _ci = ci;

        var noScenario = await ci.PostAsJsonAsync("/api/ci/runs", new { label = "x" }, Ct);
        (await h.Admin.PostAsJsonAsync("/api/admin/kill-switch", new { enabled = true }, Ct)).EnsureSuccessStatusCode();
        var killed = await StartAsync(ci, h.ScenarioId);
        (await h.Admin.PostAsJsonAsync("/api/admin/kill-switch", new { enabled = false }, Ct)).EnsureSuccessStatusCode();
        await h.StartRunAsync(); // one from the UI
        var second = await StartAsync(ci, h.ScenarioId);
        var third = await StartAsync(ci, h.ScenarioId);

        Assert.Equal(HttpStatusCode.BadRequest, noScenario.StatusCode);
        Assert.Contains("ScenarioId", await noScenario.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Conflict, killed.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
    }

    [Fact]
    public async Task A_pipeline_can_cancel_its_own_runs_only()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var (ci, token) = await TokenAsync(h);
        var (otherCi, _) = await TokenAsync(h, projectId: await TargetsTests.CreateProjectAsync(h.User));
        using var _ci = ci;
        using var _other = otherCi;
        var agent = await h.RegisterAgentAsync();
        var running = await ReadAsync(await StartAsync(ci, h.ScenarioId));
        await agent.NextJobAsync();
        (await agent.StartedAsync(running.RunId)).EnsureSuccessStatusCode();

        var foreign = await otherCi.PostAsync($"/api/ci/runs/{running.RunId}/cancel", null, Ct);
        var requested = await ci.PostAsync($"/api/ci/runs/{running.RunId}/cancel", null, Ct);
        var keepGoing = await agent.ContinueAsync(await agent.MetricsAsync(running.RunId, 0, RunHarness.Second(0)));
        (await agent.FinishedAsync(running.RunId, RunEndReason.Cancelled)).EnsureSuccessStatusCode();
        var ended = await PollAsync(ci, running.RunId);
        var again = await ci.PostAsync($"/api/ci/runs/{running.RunId}/cancel", null, Ct);
        var queued = await ReadAsync(await StartAsync(ci, h.ScenarioId));
        var cancelledAtOnce = await ReadAsync(await ci.PostAsync($"/api/ci/runs/{queued.RunId}/cancel", null, Ct));
        var audit = await h.WithDbAsync(db => db.AuditEntries.FirstAsync(a => a.EntityId == running.RunId.ToString() && a.Action == "run.cancel", Ct));

        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, requested.StatusCode);
        Assert.False(keepGoing); // the agent learns it from its next metrics answer
        Assert.Equal(("Cancelled", "Inconclusive"), (ended.Status, ended.Verdict));
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("Cancelled", cancelledAtOnce.Status);
        Assert.Equal(h.UserAccount.Id, audit.UserId);
        Assert.Contains($"\"ciTokenId\":\"{token.CiToken.Id}\"", audit.Details, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_poll_can_compare_p95_with_the_baseline_without_touching_the_verdict()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var (ci, _) = await TokenAsync(h);
        using var _ci = ci;
        var agent = await h.RegisterAgentAsync();
        async Task<CiRunDto> CompareAsync(Guid runId, string limit) =>
            await ReadAsync(await ci.GetAsync($"/api/ci/runs/{runId}?maxP95RegressionPercent={limit}", Ct));

        var first = await ReadAsync(await StartAsync(ci, h.ScenarioId));
        var active = await CompareAsync(first.RunId, "20");
        await CompleteAsync(agent, first.RunId, latencyMs: 100);
        var noBaseline = await CompareAsync(first.RunId, "20");
        (await h.User.PostAsync($"/api/runs/{first.RunId}/baseline", null, Ct)).EnsureSuccessStatusCode();
        var second = await ReadAsync(await StartAsync(ci, h.ScenarioId));
        await CompleteAsync(agent, second.RunId, latencyMs: 130);
        var tooSlow = await CompareAsync(second.RunId, "20");
        var allowed = await CompareAsync(second.RunId, "50.5");
        var notAsked = await PollAsync(ci, second.RunId);
        var invalid = await ci.GetAsync($"/api/ci/runs/{second.RunId}?maxP95RegressionPercent=-1", Ct);

        Assert.Null(active.Baseline); // no numbers before the end
        Assert.Equal((null, true), (noBaseline.Baseline!.RunId, noBaseline.Baseline.Passed));
        Assert.Equal((first.RunId, false, false), (tooSlow.Baseline!.RunId, tooSlow.Baseline.Passed, tooSlow.Baseline.ScenarioChanged));
        Assert.InRange(tooSlow.Baseline.ChangePercent!.Value, 28, 32);
        Assert.Equal("Passed", tooSlow.Verdict); // the scenario's own thresholds held
        Assert.True(allowed.Baseline!.Passed);
        Assert.Null(notAsked.Baseline);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    [Fact]
    public async Task A_baseline_from_before_an_edit_of_the_scenario_is_marked()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var (ci, _) = await TokenAsync(h);
        using var _ci = ci;
        var agent = await h.RegisterAgentAsync();
        var first = await ReadAsync(await StartAsync(ci, h.ScenarioId));
        await CompleteAsync(agent, first.RunId, latencyMs: 100);
        (await h.User.PostAsync($"/api/runs/{first.RunId}/baseline", null, Ct)).EnsureSuccessStatusCode();
        await h.WithDbAsync(db => db.Scenarios.IgnoreQueryFilters().Where(s => s.Id == h.ScenarioId).ExecuteUpdateAsync(
            s => s.SetProperty(x => x.Definition, x => x.Definition.Replace("/api/products", "/api/items")), Ct));

        var second = await ReadAsync(await StartAsync(ci, h.ScenarioId));
        await CompleteAsync(agent, second.RunId, latencyMs: 100);
        var compared = await ReadAsync(await ci.GetAsync($"/api/ci/runs/{second.RunId}?maxP95RegressionPercent=10", Ct));

        Assert.True(compared.Baseline!.ScenarioChanged);
        Assert.True(compared.Baseline.Passed);
    }

    private sealed record BaselineDto(Guid? RunId, double? P95Ms, double? ChangePercent, double MaxRegressionPercent, bool Passed, bool ScenarioChanged);

    private sealed record CheckDto(string Metric, double Limit, double Measured, bool Passed);

    private sealed record SummaryDto(
        string Sentence, long Requests, double ErrorRatePercent, double AverageRequestsPerSecond, int PeakVirtualUsers, double P95Ms, double P99Ms, CheckDto[] Checks);

    private sealed record CiRunDto(
        Guid RunId, string Status, string? Verdict, int PlannedDurationSeconds, string? Label, string? FailureReason, string? Error,
        string StatusUrl, string ReportUrl, SummaryDto? Summary, BaselineDto? Baseline);
}
