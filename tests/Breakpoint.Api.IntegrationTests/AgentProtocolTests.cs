using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Breakpoint.Api.IntegrationTests.Infrastructure;
using Breakpoint.Contracts.Agents;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Breakpoint.Api.IntegrationTests;

/// <summary>The agent API (§8.2): auth, assignment, lifecycle, idempotent ingestion, cancel and kill switch.</summary>
[Collection(RunHarness.Collection)]
public sealed class AgentProtocolTests(SqlServerFixture sql)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Agent_endpoints_need_a_valid_enabled_agent_key()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var agent = await h.RegisterAgentAsync();
        using var wrongSecret = h.CreateAgentHttpClient(agent.Id, "bpa_wrong");
        using var unknown = h.CreateAgentHttpClient(Guid.NewGuid(), agent.Secret);
        using var anonymous = h.Factory.CreateDefaultClient(new Uri("https://localhost"));
        using var malformed = h.Factory.CreateDefaultClient(new Uri("https://localhost"));
        malformed.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Agent", "not-a-key");

        Assert.Equal(HttpStatusCode.NoContent, (await agent.NextAsync()).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await wrongSecret.PostAsync("/api/agent/jobs/next", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await unknown.PostAsync("/api/agent/jobs/next", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync("/api/agent/jobs/next", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await malformed.PostAsync("/api/agent/jobs/next", null, Ct)).StatusCode);
        // A logged-in browser session is not an agent.
        Assert.Equal(HttpStatusCode.Unauthorized, (await h.Admin.PostAsync("/api/agent/jobs/next", null, Ct)).StatusCode);
    }

    [Fact]
    public async Task An_agent_key_does_not_open_user_endpoints()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var agent = await h.RegisterAgentAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, (await agent.Http.GetAsync("/api/auth/me", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await agent.Http.GetAsync("/api/admin/agents", Ct)).StatusCode);
    }

    [Fact]
    public async Task Disabling_or_rotating_locks_the_old_key_out_at_once()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var disabled = await h.RegisterAgentAsync();
        var rotated = await h.RegisterAgentAsync();
        await disabled.NextAsync(); // warms the credential cache
        await rotated.NextAsync();

        (await h.Admin.PostAsync($"/api/admin/agents/{disabled.Id}/disable", null, Ct)).EnsureSuccessStatusCode();
        var rotation = await (await h.Admin.PostAsync($"/api/admin/agents/{rotated.Id}/rotate", null, Ct))
            .Content.ReadFromJsonAsync<RunHarness.CredentialsDto>(RunHarness.Json, Ct);
        using var newKey = h.CreateAgentHttpClient(rotated.Id, rotation!.Secret);

        Assert.Equal(HttpStatusCode.Unauthorized, (await disabled.NextAsync()).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await rotated.NextAsync()).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await newKey.PostAsync("/api/agent/jobs/next", null, Ct)).StatusCode);
        (await h.Admin.PostAsync($"/api/admin/agents/{disabled.Id}/enable", null, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NoContent, (await disabled.NextAsync()).StatusCode);
    }

    [Fact]
    public async Task The_secret_is_shown_once_and_stored_only_as_a_hash()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var agent = await h.RegisterAgentAsync();

        var list = await h.Admin.GetStringAsync("/api/admin/agents", Ct);
        var stored = await h.WithDbAsync(db => db.Agents.SingleAsync(a => a.Id == agent.Id, Ct));

        var credentials = await (await h.Admin.PostAsJsonAsync("/api/admin/agents", new { name = "vm" }, Ct))
            .Content.ReadFromJsonAsync<RunHarness.CredentialsDto>(RunHarness.Json, Ct);
        Assert.Equal(
            $"Agent__ControlPlaneUrl=https://localhost/\nAgent__Id={credentials!.Agent.Id}\nAgent__Secret={credentials.Secret}\n",
            credentials.EnvFile);
        Assert.StartsWith("bpa_", agent.Secret, StringComparison.Ordinal);
        Assert.True(agent.Secret.Length >= 40);
        Assert.DoesNotContain(agent.Secret, list, StringComparison.Ordinal);
        Assert.Equal(32, stored.SecretHash.Length);
        Assert.Equal(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(agent.Secret)), stored.SecretHash);
    }

    [Fact]
    public async Task Only_admins_manage_agents()
    {
        await using var h = await RunHarness.StartAsync(sql);

        Assert.Equal(HttpStatusCode.Forbidden, (await h.User.GetAsync("/api/admin/agents", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.User.PostAsJsonAsync("/api/admin/agents", new { name = "x" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.User.PostAsJsonAsync("/api/admin/kill-switch", new { enabled = true }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.User.GetAsync("/api/admin/audit", Ct)).StatusCode);
    }

    [Fact]
    public async Task A_queued_run_is_handed_out_with_its_snapshot_origin_and_caps()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var agent = await h.RegisterAgentAsync();
        var other = await h.RegisterAgentAsync();
        var run = await h.StartRunAsync();

        var job = await agent.NextJobAsync();
        var none = await other.NextJobAsync();
        var after = await h.GetRunAsync(run.Id);

        Assert.NotNull(job);
        Assert.Equal(run.Id, job.RunId);
        Assert.Equal(h.Site.HttpOrigin, job.Origin);
        Assert.Equal("/api/products", job.Scenario.Steps[0].Path);
        Assert.Equal(200, job.Caps.MaxVirtualUsers);
        Assert.Null(none);
        Assert.Equal("Assigned", after.Status);
    }

    [Fact]
    public async Task A_waiting_long_poll_wakes_up_when_a_run_is_queued()
    {
        await using var h = await RunHarness.StartAsync(sql, new Dictionary<string, string?> { ["Agents:LongPollSeconds"] = "10" });
        var agent = await h.RegisterAgentAsync();
        await agent.NextJobAsync(); // nothing queued: the signal is now "empty"

        var polling = agent.NextJobAsync();
        await Task.Delay(300, Ct);
        var run = await h.StartRunAsync();
        var job = await polling.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        Assert.Equal(run.Id, job?.RunId);
    }

    [Fact]
    public async Task Two_agents_never_get_the_same_run()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var agents = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => h.RegisterAgentAsync()));
        var run = await h.StartRunAsync();

        var jobs = await Task.WhenAll(agents.Select(a => a.NextJobAsync()));

        Assert.Equal(run.Id, Assert.Single(jobs, j => j is not null)!.RunId);
    }

    [Fact]
    public async Task A_queued_run_that_is_locked_during_a_poll_is_handed_out_once_the_lock_is_gone()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var agent = await h.RegisterAgentAsync();
        var run = await h.StartRunAsync();
        await using var connection = new SqlConnection(sql.RunsConnectionString);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var command = connection.CreateCommand();
        command.Transaction = (SqlTransaction)transaction;
        command.CommandText = "UPDATE [Runs] SET [Label] = N'locked', [Status] = [Status] WHERE [Id] = @id";
        command.Parameters.AddWithValue("@id", run.Id);
        await command.ExecuteNonQueryAsync(Ct);

        // READPAST skips the locked row: an empty answer here does not mean the queue is empty.
        var whileLocked = await agent.NextJobAsync();
        await transaction.RollbackAsync(Ct);
        var afterwards = await agent.NextJobAsync();

        Assert.Null(whileLocked);
        Assert.Equal(run.Id, afterwards?.RunId);
    }

    [Fact]
    public async Task Full_lifecycle_with_metrics_and_a_user_cancel()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var agent = await h.RegisterAgentAsync();
        var run = await h.StartRunAsync();
        await agent.NextJobAsync();

        var started = await agent.ContinueAsync(await agent.StartedAsync(run.Id));
        var running = await h.GetRunAsync(run.Id);
        var first = await agent.ContinueAsync(await agent.MetricsAsync(run.Id, 0, RunHarness.Second(0, requests: 10, latencyMs: 100)));
        (await h.User.PostAsync($"/api/runs/{run.Id}/cancel", null, Ct)).EnsureSuccessStatusCode();
        var afterCancel = await agent.ContinueAsync(await agent.MetricsAsync(run.Id, 1, RunHarness.Second(1, requests: 20, latencyMs: 300)));
        var finished = await agent.FinishedAsync(run.Id, RunEndReason.Cancelled);
        var ended = await h.GetRunAsync(run.Id);
        var all = (await h.User.GetFromJsonAsync<List<RunHarness.PointDto>>($"/api/runs/{run.Id}/series", RunHarness.Json, Ct))!;
        var step1 = (await h.User.GetFromJsonAsync<List<RunHarness.PointDto>>($"/api/runs/{run.Id}/series?stepIndex=1", RunHarness.Json, Ct))!;

        Assert.True(started);
        Assert.Equal("Running", running.Status);
        Assert.True(first);
        Assert.False(afterCancel);
        Assert.Equal(HttpStatusCode.NoContent, finished.StatusCode);
        Assert.Equal("Cancelled", ended.Status);
        // docs/kql/runs-by-verdict.kql reads these values.
        var log = Assert.Single(h.Logs.Entries, e => e.Values.TryGetValue("{OriginalFormat}", out var f) && $"{f}".StartsWith("Run {RunId} ended", StringComparison.Ordinal));
        Assert.Equal((run.Id, "Cancelled", "Inconclusive", "Manual"), ((Guid)log.Values["RunId"]!, $"{log.Values["Status"]}", $"{log.Values["Verdict"]}", $"{log.Values["Trigger"]}"));
        // Whole-scenario points: both steps merged (2 × 10, then 2 × 20 requests).
        Assert.Equal([0, 1], all.Select(p => p.Second));
        Assert.Equal([20, 40], all.Select(p => p.Requests));
        Assert.InRange(all[0].P95Ms, 100, 100.1);
        Assert.InRange(all[1].P95Ms, 300, 300.3);
        Assert.Equal([10, 20], step1.Select(p => p.Requests));
    }

    [Fact]
    public async Task A_repeated_batch_overwrites_instead_of_doubling()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var agent = await h.RegisterAgentAsync();
        var run = await h.StartRunAsync();
        await agent.NextJobAsync();
        await agent.StartedAsync(run.Id);

        (await agent.MetricsAsync(run.Id, 0, RunHarness.Second(0), RunHarness.Second(1))).EnsureSuccessStatusCode();
        (await agent.MetricsAsync(run.Id, 0, RunHarness.Second(0), RunHarness.Second(1))).EnsureSuccessStatusCode();
        var rows = await h.WithDbAsync(db => db.RunSeconds.IgnoreQueryFilters().Where(s => s.RunId == run.Id).ToListAsync(Ct));

        Assert.Equal(6, rows.Count); // 2 seconds × (2 steps + whole scenario)
        Assert.Equal(40, rows.Where(r => r.StepIndex == -1).Sum(r => r.Requests));
    }

    [Fact]
    public async Task A_gzip_compressed_batch_is_accepted()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var agent = await h.RegisterAgentAsync();
        var run = await h.StartRunAsync();
        await agent.NextJobAsync();
        await agent.StartedAsync(run.Id);

        var response = await agent.Http.PostAsync($"/api/agent/runs/{run.Id}/metrics", Gzip(new MetricsBatch(0, RunHarness.Second(0), 5)), Ct);

        Assert.True(await agent.ContinueAsync(response));
        Assert.Equal(3, await h.WithDbAsync(db => db.RunSeconds.IgnoreQueryFilters().CountAsync(s => s.RunId == run.Id, Ct)));
    }

    [Fact]
    public async Task A_compressed_body_that_inflates_beyond_the_limit_is_refused()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var agent = await h.RegisterAgentAsync();
        var run = await h.StartRunAsync();
        await agent.NextJobAsync();
        await agent.StartedAsync(run.Id);
        // ~50 KB on the wire, 10 MB once inflated.
        var bomb = "{\"sequence\":0,\"cpuPercent\":0,\"seconds\":[],\"x\":\"" + new string('a', 10 * 1024 * 1024) + "\"}";

        var response = await agent.Http.PostAsync($"/api/agent/runs/{run.Id}/metrics", GzipRaw(bomb), Ct);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    public static TheoryData<string, StepSecond[]> InvalidBatches()
    {
        var valid = RunHarness.Second(0);
        return new()
        {
            { "counts don't add up", [valid[0] with { Requests = 11 }, valid[1]] },
            { "extraction errors not in the total", [valid[0] with { ExtractionErrors = 1 }, valid[1]] },
            { "negative extraction errors", [valid[0] with { ExtractionErrors = -1, Successes = 11 }, valid[1]] },
            { "histogram mismatch", [valid[0] with { Histogram = RunHarness.Second(0, requests: 3)[0].Histogram }, valid[1]] },
            { "unknown step", [valid[0], valid[1] with { StepIndex = 5 }] },
            { "missing step", [valid[0]] },
            { "duplicate row", [valid[0], valid[0]] },
            { "second after the run", [.. RunHarness.Second(10_000)] },
            { "too many virtual users", [valid[0] with { ActiveVirtualUsers = 5_000 }, valid[1] with { ActiveVirtualUsers = 5_000 }] },
            { "garbage histogram", [valid[0] with { Histogram = [9, 9, 9] }, valid[1]] },
            { "negative count", [valid[0] with { Successes = 20, HttpErrors = -10 }, valid[1]] },
        };
    }

    [Theory]
    [MemberData(nameof(InvalidBatches))]
    public async Task Inconsistent_batches_are_rejected_and_nothing_is_stored(string reason, StepSecond[] rows)
    {
        await using var h = await RunHarness.StartAsync(sql);
        var agent = await h.RegisterAgentAsync();
        var run = await h.StartRunAsync();
        await agent.NextJobAsync();
        await agent.StartedAsync(run.Id);

        var response = await agent.MetricsAsync(run.Id, 0, rows);

        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{reason}: {response.StatusCode}");
        Assert.Equal(0, await h.WithDbAsync(db => db.RunSeconds.IgnoreQueryFilters().CountAsync(s => s.RunId == run.Id, Ct)));
    }

    [Fact]
    public async Task An_agent_cannot_touch_another_agents_run()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var owner = await h.RegisterAgentAsync();
        var intruder = await h.RegisterAgentAsync();
        var run = await h.StartRunAsync();
        await owner.NextJobAsync();

        Assert.Equal(HttpStatusCode.NotFound, (await intruder.StartedAsync(run.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await intruder.MetricsAsync(run.Id, 0, RunHarness.Second(0))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await intruder.FinishedAsync(run.Id, RunEndReason.Completed)).StatusCode);
        Assert.Equal("Assigned", (await h.GetRunAsync(run.Id)).Status);
    }

    [Fact]
    public async Task Completion_and_failure_reports_end_the_run_once()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var agent = await h.RegisterAgentAsync();
        var completed = await h.StartRunAsync();
        await agent.NextJobAsync();
        await agent.StartedAsync(completed.Id);
        (await agent.FinishedAsync(completed.Id, RunEndReason.Completed)).EnsureSuccessStatusCode();
        // A late, contradicting report changes nothing.
        (await agent.FinishedAsync(completed.Id, RunEndReason.Failed, "late")).EnsureSuccessStatusCode();

        var failed = await h.StartRunAsync();
        await agent.NextJobAsync();
        await agent.StartedAsync(failed.Id);
        (await agent.FinishedAsync(failed.Id, RunEndReason.Failed, "example.com resolves to 10.0.0.1")).EnsureSuccessStatusCode();

        var first = await h.GetRunAsync(completed.Id);
        var second = await h.GetRunAsync(failed.Id);
        Assert.Equal(("Completed", null), (first.Status, first.Error));
        Assert.Equal(("Failed", "AgentError"), (second.Status, second.FailureReason));
        Assert.Contains("10.0.0.1", second.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_run_cancelled_before_the_agent_started_is_not_started()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var agent = await h.RegisterAgentAsync();
        var run = await h.StartRunAsync();
        await agent.NextJobAsync();
        (await h.User.PostAsync($"/api/runs/{run.Id}/cancel", null, Ct)).EnsureSuccessStatusCode();

        var go = await agent.ContinueAsync(await agent.StartedAsync(run.Id));

        Assert.False(go);
        Assert.Equal("Cancelled", (await h.GetRunAsync(run.Id)).Status);
    }

    [Fact]
    public async Task The_kill_switch_stops_running_runs_cancels_queued_ones_and_hands_out_nothing()
    {
        await using var h = await RunHarness.StartAsync(sql, new Dictionary<string, string?> { ["Safety:MaxRunsPerUserPerDay"] = "5" });
        var agent = await h.RegisterAgentAsync();
        var running = await h.StartRunAsync();
        await agent.NextJobAsync();
        await agent.StartedAsync(running.Id);
        var queued = await h.StartRunAsync();

        (await h.Admin.PostAsJsonAsync("/api/admin/kill-switch", new { enabled = true }, Ct)).EnsureSuccessStatusCode();
        var keepGoing = await agent.ContinueAsync(await agent.MetricsAsync(running.Id, 0, RunHarness.Second(0)));
        var job = await agent.NextJobAsync();
        var audit = await h.Admin.GetStringAsync("/api/admin/audit", Ct);

        Assert.False(keepGoing);
        Assert.Null(job);
        Assert.Equal("Cancelled", (await h.GetRunAsync(queued.Id)).Status);
        Assert.True((await h.GetRunAsync(running.Id)).CancelRequested);
        Assert.Contains("killswitch.set", audit, StringComparison.Ordinal);
        Assert.True((await h.Admin.GetFromJsonAsync<KillSwitchDto>("/api/admin/kill-switch", Ct))!.Enabled);
    }

    [Fact]
    public async Task An_agent_asking_for_work_mid_run_has_restarted_and_its_old_run_is_lost()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var agent = await h.RegisterAgentAsync();
        var first = await h.StartRunAsync();
        await agent.NextJobAsync();
        await agent.StartedAsync(first.Id);
        var second = await h.StartRunAsync();

        var job = await agent.NextJobAsync();
        var lost = await h.GetRunAsync(first.Id);

        Assert.Equal(second.Id, job?.RunId);
        Assert.Equal(("Failed", "AgentLost"), (lost.Status, lost.FailureReason));
        // The AgentLost alert (§16.3, docs/kql/agent-lost.kql) reads this Reason, like the watchdog's.
        var log = Assert.Single(h.Logs.Entries, e => e.Values.TryGetValue("RunId", out var id) && Equals(id, first.Id) && e.Level == LogLevel.Warning);
        Assert.Equal("AgentLost", log.Values["Reason"]?.ToString());
        Assert.Equal(agent.Id, log.Values["AgentId"]);
    }

    [Fact]
    public async Task An_agent_that_lost_the_job_response_gets_the_same_run_again_once()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var agent = await h.RegisterAgentAsync();
        var run = await h.StartRunAsync();

        var first = await agent.NextJobAsync();
        var again = await agent.NextJobAsync(); // the first answer never arrived
        var third = await agent.NextJobAsync(); // and neither did the second: give up on it
        var failed = await h.GetRunAsync(run.Id);

        Assert.Equal(run.Id, first?.RunId);
        Assert.Equal(run.Id, again?.RunId);
        Assert.Null(third);
        Assert.Equal(("Failed", "AgentDidNotStart"), (failed.Status, failed.FailureReason));
    }

    [Fact]
    public async Task Heartbeats_make_an_agent_online_with_its_current_run()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var agent = await h.RegisterAgentAsync();
        var run = await h.StartRunAsync();
        await agent.NextJobAsync();

        var before = await ListAgentsAsync(h);
        (await agent.Http.PostAsJsonAsync("/api/agent/heartbeat", new HeartbeatRequest("1.2.3", 12.5, 200, 7, run.Id), Ct)).EnsureSuccessStatusCode();
        var after = await ListAgentsAsync(h);
        h.Clock.Advance(TimeSpan.FromSeconds(31));
        var stale = await ListAgentsAsync(h);
        var persisted = await h.WithDbAsync(db => db.Agents.SingleAsync(a => a.Id == agent.Id, Ct));

        Assert.False(before.Single(a => a.Id == agent.Id).Online);
        var online = after.Single(a => a.Id == agent.Id);
        Assert.True(online.Online);
        Assert.Equal(("1.2.3", run.Id), (online.Version, online.CurrentRunId));
        Assert.False(stale.Single(a => a.Id == agent.Id).Online);
        Assert.Equal("1.2.3", persisted.Version);
    }

    private static async Task<List<RunHarness.AgentDto>> ListAgentsAsync(RunHarness h) =>
        (await h.Admin.GetFromJsonAsync<List<RunHarness.AgentDto>>("/api/admin/agents", RunHarness.Json, Ct))!;

    private static ByteArrayContent Gzip(MetricsBatch batch) => GzipRaw(JsonSerializer.Serialize(batch, RunHarness.Json));

    private static ByteArrayContent GzipRaw(string json)
    {
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
        {
            gzip.Write(Encoding.UTF8.GetBytes(json));
        }

        var content = new ByteArrayContent(buffer.ToArray());
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        content.Headers.ContentEncoding.Add("gzip");
        return content;
    }

    private sealed record KillSwitchDto(bool Enabled);
}
