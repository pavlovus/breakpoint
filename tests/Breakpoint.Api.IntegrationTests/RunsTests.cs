using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Breakpoint.Api.Features.Targets;
using Breakpoint.Api.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Breakpoint.Api.IntegrationTests;

/// <summary>Starting, reading, listing and cancelling runs from the UI API (FR-05 AC2/AC4/AC6/AC7).</summary>
[Collection(RunHarness.Collection)]
public sealed class RunsTests(SqlServerFixture sql)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Starting_a_run_queues_it_with_a_snapshot_and_an_audit_entry()
    {
        await using var h = await RunHarness.StartAsync(sql);

        var response = await h.StartRunResponseAsync(label: "abc123");
        var run = await response.Content.ReadFromJsonAsync<RunHarness.RunDto>(RunHarness.Json, Ct);
        var page = await h.User.GetFromJsonAsync<PageDto>($"/api/projects/{h.ProjectId}/runs", RunHarness.Json, Ct);
        var (snapshot, audit) = await h.WithDbAsync(async db => (
            await db.Runs.IgnoreQueryFilters().Where(r => r.Id == run!.Id).Select(r => r.ScenarioSnapshot).SingleAsync(Ct),
            await db.AuditEntries.Where(a => a.EntityId == run!.Id.ToString()).SingleAsync(Ct)));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("Queued", run!.Status);
        Assert.Equal(h.Site.HttpOrigin, run.TargetOrigin);
        Assert.Equal((30, 10, "abc123"), (run.PlannedDurationSeconds, run.PeakVirtualUsers, run.Label));
        Assert.Contains("\"/api/products\"", snapshot, StringComparison.Ordinal);
        Assert.Equal("run.start", audit.Action);
        Assert.Equal(h.UserAccount.Id, audit.UserId);
        Assert.Contains("\"peakVirtualUsers\":10", audit.Details, StringComparison.Ordinal);
        Assert.Contains("\"trigger\":\"Manual\"", audit.Details, StringComparison.Ordinal);
        Assert.Equal(run.Id, Assert.Single(page!.Items).Id);
        Assert.Equal(1, page.Total);
    }

    [Fact]
    public async Task Ownership_is_rechecked_at_start_and_a_missing_file_refuses_the_run()
    {
        await using var h = await RunHarness.StartAsync(sql);
        h.Site.Handler = context =>
        {
            context.Response.StatusCode = 404;
            return Task.CompletedTask;
        };

        var response = await h.StartRunResponseAsync();
        var body = await response.Content.ReadAsStringAsync(Ct);
        var target = await h.User.GetFromJsonAsync<TargetsTests.TargetDto>($"/api/targets/{h.TargetId}", RunHarness.Json, Ct);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("re-check failed", body, StringComparison.Ordinal);
        Assert.Contains("404", body, StringComparison.Ordinal);
        Assert.Equal("Unverified", target!.Status);
        Assert.Equal(0, await h.WithDbAsync(db => db.Runs.IgnoreQueryFilters().CountAsync(r => r.ProjectId == h.ProjectId, Ct)));
    }

    [Fact]
    public async Task A_target_verified_by_dns_is_rechecked_by_dns_before_the_run()
    {
        var dns = new FakeDns();
        await using var h = await RunHarness.StartAsync(sql, services: s => s.AddSingleton<IDnsTxtLookup>(dns));
        var target = await TargetsTests.CreateTargetAsync(h.User, h.ProjectId, $"http://localhost:{h.Site.Port}");
        dns.Records["_breakpoint-verify.localhost"] = [target.Verification.FileContent];
        (await h.User.PostAsJsonAsync($"/api/targets/{target.Id}/verify", new { method = "DnsTxt" }, Ct)).EnsureSuccessStatusCode();
        var scenario = await h.CreateScenarioAsync(targetId: target.Id);

        var allowed = await h.User.PostAsync($"/api/scenarios/{scenario}/runs", null, Ct);
        dns.Records.Clear();
        var refused = await h.User.PostAsync($"/api/scenarios/{scenario}/runs", null, Ct);

        Assert.Equal(HttpStatusCode.Created, allowed.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("There is no TXT record", await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_expired_verification_refuses_the_run()
    {
        await using var h = await RunHarness.StartAsync(sql);
        h.Clock.Advance(TimeSpan.FromDays(31));
        await h.User.LoginAsync(h.UserAccount.Email!, ApiFactory.Password);

        var response = await h.StartRunResponseAsync();

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("not verified", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Deleting_the_project_does_not_reset_the_daily_quota()
    {
        await using var h = await RunHarness.StartAsync(sql, new Dictionary<string, string?> { ["Safety:MaxRunsPerUserPerDay"] = "1" });
        await h.StartRunAsync();
        (await h.User.DeleteAsync($"/api/projects/{h.ProjectId}", Ct)).EnsureSuccessStatusCode();
        await h.SetUpProjectAsync();

        var second = await h.StartRunResponseAsync();

        Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
    }

    [Fact]
    public async Task The_daily_quota_is_enforced()
    {
        await using var h = await RunHarness.StartAsync(sql, new Dictionary<string, string?> { ["Safety:MaxRunsPerUserPerDay"] = "2" });

        await h.StartRunAsync();
        await h.StartRunAsync();
        var third = await h.StartRunResponseAsync();

        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        Assert.Contains("at most 2 runs", await third.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_scenario_above_todays_caps_cannot_start()
    {
        await using var h = await RunHarness.StartAsync(sql);
        // Same database, but the platform's caps were lowered after the scenario (10 VUs) was saved.
        await using var lowered = new ApiFactory(
            sql.RunsConnectionString, new Dictionary<string, string?>(ApiFactory.LocalTargetSettings(h.Site.Port)) { ["Safety:MaxVirtualUsers"] = "5" });
        using var client = lowered.CreateBrowserClient();
        await client.LoginAsync(h.UserAccount.Email!, ApiFactory.Password);

        var response = await client.PostAsJsonAsync($"/api/scenarios/{h.ScenarioId}/runs", new { }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("definition.stages[0].targetVirtualUsers", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_kill_switch_refuses_new_runs()
    {
        await using var h = await RunHarness.StartAsync(sql);
        (await h.Admin.PostAsJsonAsync("/api/admin/kill-switch", new { enabled = true }, Ct)).EnsureSuccessStatusCode();

        var refused = await h.StartRunResponseAsync();
        (await h.Admin.PostAsJsonAsync("/api/admin/kill-switch", new { enabled = false }, Ct)).EnsureSuccessStatusCode();
        var allowed = await h.StartRunResponseAsync();

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("kill switch", await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Created, allowed.StatusCode);
    }

    [Fact]
    public async Task A_queued_run_is_cancelled_at_once_and_an_ended_run_cannot_be_cancelled_again()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var run = await h.StartRunAsync();

        var first = await h.User.PostAsync($"/api/runs/{run.Id}/cancel", null, Ct);
        var second = await h.User.PostAsync($"/api/runs/{run.Id}/cancel", null, Ct);
        var after = await h.GetRunAsync(run.Id);

        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal("Cancelled", after.Status);
        Assert.NotNull(after.EndedAt);
        Assert.Equal(2, await h.WithDbAsync(db => db.AuditEntries.CountAsync(a => a.EntityId == run.Id.ToString(), Ct)));
    }

    [Fact]
    public async Task Cancelling_requires_the_antiforgery_header()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var run = await h.StartRunAsync();
        // The user's own session cookie, but none of the antiforgery cookie/header pair: a cross-site POST.
        using var withHeader = h.Factory.CreateBrowserClient();
        var login = await withHeader.LoginAsync(h.UserAccount.Email!, ApiFactory.Password);
        var authCookie = login.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("bp_auth=", StringComparison.Ordinal)).Split(';')[0];
        using var noHeader = h.Factory.CreateBrowserClient(sendAntiforgeryHeader: false);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/runs/{run.Id}/cancel");
        request.Headers.Add("Cookie", authCookie);

        var response = await noHeader.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("Queued", (await h.GetRunAsync(run.Id)).Status);
    }

    [Fact]
    public async Task Another_users_runs_are_invisible_and_untouchable()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var run = await h.StartRunAsync();
        var (other, _) = await h.Factory.LoginAsNewUserAsync();
        using var _other = other;

        var start = await other.PostAsJsonAsync($"/api/scenarios/{h.ScenarioId}/runs", new { }, Ct);
        var list = await other.GetAsync($"/api/projects/{h.ProjectId}/runs", Ct);
        var get = await other.GetAsync($"/api/runs/{run.Id}", Ct);
        var series = await other.GetAsync($"/api/runs/{run.Id}/series", Ct);
        var cancel = await other.PostAsync($"/api/runs/{run.Id}/cancel", null, Ct);

        Assert.Equal(HttpStatusCode.NotFound, start.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, list.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, series.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, cancel.StatusCode);
        Assert.Equal("Queued", (await h.GetRunAsync(run.Id)).Status);
    }

    [Fact]
    public async Task Deleting_a_scenario_keeps_its_runs()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var run = await h.StartRunAsync();

        var deleted = await h.User.DeleteAsync($"/api/scenarios/{h.ScenarioId}", Ct);
        var after = await h.GetRunAsync(run.Id);

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Null(after.ScenarioId);
        Assert.StartsWith("Browse", after.ScenarioName, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Deleting_a_project_deletes_its_runs_and_their_seconds()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var run = await h.StartRunAsync();
        var agent = await h.RegisterAgentAsync();
        await agent.NextJobAsync();
        await agent.StartedAsync(run.Id);
        (await agent.MetricsAsync(run.Id, 0, RunHarness.Second(0))).EnsureSuccessStatusCode();

        var deleted = await h.User.DeleteAsync($"/api/projects/{h.ProjectId}", Ct);

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(0, await h.WithDbAsync(db => db.RunSeconds.IgnoreQueryFilters().CountAsync(s => s.RunId == run.Id, Ct)));
    }

    [Fact]
    public async Task A_run_keeps_showing_the_scenario_it_ran_after_edits_and_only_to_its_owner()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var run = await h.StartRunAsync();
        var scenario = await h.User.GetFromJsonAsync<JsonElement>($"/api/scenarios/{h.ScenarioId}", Ct);
        var edited = new
        {
            name = "Edited",
            targetId = h.TargetId,
            version = scenario.GetProperty("version").GetInt32(),
            definition = new
            {
                steps = new object[] { new { name = "Only", method = "GET", path = "/" } },
                stages = new object[] { new { durationSeconds = 10, targetVirtualUsers = 1 } },
            },
        };
        (await h.User.PutAsJsonAsync($"/api/scenarios/{h.ScenarioId}", edited, Ct)).EnsureSuccessStatusCode();
        var (other, _) = await h.Factory.LoginAsNewUserAsync();

        var snapshot = await h.User.GetFromJsonAsync<JsonElement>($"/api/runs/{run.Id}/scenario", Ct);
        var foreign = await other.GetAsync($"/api/runs/{run.Id}/scenario", Ct);

        Assert.Equal(["List", "Search"], snapshot.GetProperty("steps").EnumerateArray().Select(s => s.GetProperty("name").GetString()));
        Assert.Equal(500, snapshot.GetProperty("thresholds").GetProperty("p95LatencyMs").GetDouble());
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        other.Dispose();
    }

    [Fact]
    public async Task Paging_is_bounded()
    {
        await using var h = await RunHarness.StartAsync(sql);

        var tooBig = await h.User.GetAsync($"/api/projects/{h.ProjectId}/runs?pageSize=1000", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, tooBig.StatusCode);
    }

    private sealed record PageDto(IReadOnlyList<RunHarness.RunDto> Items, int Page, int PageSize, int Total);
}
