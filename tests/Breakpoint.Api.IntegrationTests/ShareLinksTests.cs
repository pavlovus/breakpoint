using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Breakpoint.Api.IntegrationTests.Infrastructure;
using Breakpoint.Contracts.Agents;
using Microsoft.EntityFrameworkCore;

namespace Breakpoint.Api.IntegrationTests;

/// <summary>F-15: share links (FR-08 AC5, ADR-041).</summary>
[Collection(RunHarness.Collection)]
public sealed class ShareLinksTests(SqlServerFixture sql)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<Guid> EndedRunAsync(RunHarness h, RunHarness.AgentClient agent, Guid? scenarioId = null, int steps = 2)
    {
        var run = await h.StartRunAsync(scenarioId);
        Assert.Equal(run.Id, (await agent.NextJobAsync())!.RunId);
        (await agent.StartedAsync(run.Id)).EnsureSuccessStatusCode();
        (await agent.MetricsAsync(run.Id, 0, [.. Enumerable.Range(0, 10).Select(s => RunHarness.Second(s, steps: steps))])).EnsureSuccessStatusCode();
        (await agent.FinishedAsync(run.Id, RunEndReason.Completed)).EnsureSuccessStatusCode();
        return run.Id;
    }

    private static async Task<CreatedDto> ShareAsync(RunHarness h, Guid runId)
    {
        var response = await h.User.PostAsync($"/api/runs/{runId}/share", null, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CreatedDto>(RunHarness.Json, Ct))!;
    }

    [Fact]
    public async Task Anyone_with_the_link_reads_the_report_but_nothing_of_the_scenario_beyond_name_and_thresholds()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var agent = await h.RegisterAgentAsync();
        var scenario = await h.User.PostAsJsonAsync($"/api/projects/{h.ProjectId}/scenarios", new
        {
            name = "Checkout",
            targetId = h.TargetId,
            definition = new
            {
                steps = new object[]
                {
                    new { name = "Pay", method = "POST", path = "/api/pay", headers = new[] { new { name = "X-Api-Key", value = "header-secret-1234" } }, body = "{\"card\":\"body-secret-5678\"}" },
                },
                stages = new object[] { new { durationSeconds = 10, targetVirtualUsers = 5 } },
                thresholds = new { p95LatencyMs = 500 },
            },
        }, Ct);
        scenario.EnsureSuccessStatusCode();
        var runId = await EndedRunAsync(h, agent, (await scenario.Content.ReadFromJsonAsync<RunHarness.IdDto>(Ct))!.Id, steps: 1);

        var created = await ShareAsync(h, runId);
        using var anonymous = h.Factory.CreateClient();
        var shared = await anonymous.GetAsync($"/api/shared/{created.Token}", Ct);
        var body = await shared.Content.ReadAsStringAsync(Ct);
        var status = await h.User.GetFromJsonAsync<StatusDto>($"/api/runs/{runId}/share", RunHarness.Json, Ct);
        var stored = await h.WithDbAsync(db => db.ShareLinks.IgnoreQueryFilters().SingleAsync(l => l.RunId == runId, Ct));

        Assert.StartsWith("bps_", created.Token, StringComparison.Ordinal);
        Assert.Equal(47, created.Token.Length); // 256 bits (FR-08 AC5 asks for ≥ 128)
        Assert.EndsWith($"/r/{created.Token}", created.Url, StringComparison.Ordinal);
        Assert.Equal(created.CreatedAt, status!.CreatedAt);
        Assert.Equal(SHA256.HashData(Encoding.UTF8.GetBytes(created.Token)), stored.TokenHash);

        Assert.Equal(HttpStatusCode.OK, shared.StatusCode);
        Assert.Equal("no-store", shared.Headers.CacheControl?.ToString());
        var json = JsonDocument.Parse(body).RootElement;
        Assert.Equal("Checkout", json.GetProperty("scenarioName").GetString());
        Assert.Equal(500, json.GetProperty("thresholds").GetProperty("p95LatencyMs").GetDouble());
        Assert.Equal("Pay", json.GetProperty("report").GetProperty("summary").GetProperty("steps")[0].GetProperty("name").GetString());
        Assert.Equal(10, json.GetProperty("series").GetArrayLength());
        // The allow-list: no headers, bodies, error text or owner/agent/project ids.
        Assert.DoesNotContain("header-secret-1234", body, StringComparison.Ordinal);
        Assert.DoesNotContain("body-secret-5678", body, StringComparison.Ordinal);
        foreach (var name in new[] { "scenarioSnapshot", "headers", "body", "error", "projectId", "scenarioId", "agentId", "startedByUserId" })
        {
            Assert.False(json.TryGetProperty(name, out _), name);
        }
    }

    [Fact]
    public async Task A_new_link_replaces_the_old_one_and_revoking_stops_it_at_once()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var agent = await h.RegisterAgentAsync();
        var runId = await EndedRunAsync(h, agent);
        using var anonymous = h.Factory.CreateClient();

        var first = await ShareAsync(h, runId);
        var second = await ShareAsync(h, runId);
        var firstAfterSecond = await anonymous.GetAsync($"/api/shared/{first.Token}", Ct);
        var secondBeforeRevoke = await anonymous.GetAsync($"/api/shared/{second.Token}", Ct);
        var revoke = await h.User.DeleteAsync($"/api/runs/{runId}/share", Ct);
        var revokeAgain = await h.User.DeleteAsync($"/api/runs/{runId}/share", Ct);
        var secondAfterRevoke = await anonymous.GetAsync($"/api/shared/{second.Token}", Ct);
        var status = await h.User.GetAsync($"/api/runs/{runId}/share", Ct);
        var audit = await h.WithDbAsync(db => db.AuditEntries.Where(a => a.EntityId == runId.ToString() && a.Action.StartsWith("run.")).Select(a => a.Action).ToListAsync(Ct));
        var links = await h.WithDbAsync(db => db.ShareLinks.IgnoreQueryFilters().CountAsync(l => l.RunId == runId && l.RevokedAt != null, Ct));

        Assert.NotEqual(first.Token, second.Token);
        Assert.Equal(HttpStatusCode.NotFound, firstAfterSecond.StatusCode);
        Assert.Equal(HttpStatusCode.OK, secondBeforeRevoke.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, revokeAgain.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, secondAfterRevoke.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, status.StatusCode);
        Assert.Equal(2, links); // revoked rows stay for the audit trail
        Assert.Equal(2, audit.Count(a => a == "run.share"));
        Assert.Equal(1, audit.Count(a => a == "run.unshare"));
    }

    [Fact]
    public async Task Only_the_owner_shares_and_bad_tokens_all_look_the_same()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var agent = await h.RegisterAgentAsync();
        var ended = await EndedRunAsync(h, agent);
        var created = await ShareAsync(h, ended);
        var (stranger, _) = await h.Factory.LoginAsNewUserAsync();
        using var _stranger = stranger;
        using var anonymous = h.Factory.CreateBrowserClient();

        var strangerCreate = await stranger.PostAsync($"/api/runs/{ended}/share", null, Ct);
        var strangerGet = await stranger.GetAsync($"/api/runs/{ended}/share", Ct);
        var strangerRevoke = await stranger.DeleteAsync($"/api/runs/{ended}/share", Ct);
        var anonymousCreate = await anonymous.PostAsync($"/api/runs/{ended}/share", null, Ct);
        var unknown = await anonymous.GetAsync($"/api/shared/bps_{new string('A', 43)}", Ct);
        var malformed = await anonymous.GetAsync("/api/shared/not-a-token", Ct);
        var stillShared = await anonymous.GetAsync($"/api/shared/{created.Token}", Ct);

        Assert.Equal(HttpStatusCode.NotFound, strangerCreate.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, strangerGet.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, strangerRevoke.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousCreate.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, malformed.StatusCode);
        Assert.Equal(HttpStatusCode.OK, stillShared.StatusCode); // the stranger's revoke touched nothing
    }

    [Fact]
    public async Task A_link_made_during_the_run_follows_it_to_its_report_and_stops_when_revoked()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var agent = await h.RegisterAgentAsync();
        using var anonymous = h.Factory.CreateClient();
        var run = await h.StartRunAsync();
        var created = await ShareAsync(h, run.Id);
        async Task<JsonElement> ReadAsync() => await anonymous.GetFromJsonAsync<JsonElement>($"/api/shared/{created.Token}", Ct);

        var queued = await ReadAsync();
        await agent.NextJobAsync();
        await agent.StartedAsync(run.Id);
        (await agent.MetricsAsync(run.Id, 0, RunHarness.Second(0), RunHarness.Second(1))).EnsureSuccessStatusCode();
        var running = await ReadAsync();
        var summaryDuringRun = await h.WithDbAsync(db => db.RunSummaries.IgnoreQueryFilters().AnyAsync(s => s.RunId == run.Id, Ct));
        (await agent.FinishedAsync(run.Id, RunEndReason.Completed)).EnsureSuccessStatusCode();
        var ended = await ReadAsync();
        (await h.User.DeleteAsync($"/api/runs/{run.Id}/share", Ct)).EnsureSuccessStatusCode();
        var revoked = await anonymous.GetAsync($"/api/shared/{created.Token}", Ct);

        Assert.Equal(("Queued", JsonValueKind.Null, 0), Describe(queued));
        Assert.Equal(("Running", JsonValueKind.Null, 2), Describe(running));
        Assert.False(summaryDuringRun); // a summary of half a run must not be stored
        Assert.Equal(("Completed", JsonValueKind.Object, 2), Describe(ended));
        Assert.Equal(HttpStatusCode.NotFound, revoked.StatusCode);

        static (string?, JsonValueKind, int) Describe(JsonElement shared) =>
            (shared.GetProperty("status").GetString(), shared.GetProperty("report").ValueKind, shared.GetProperty("series").GetArrayLength());
    }

    [Fact]
    public async Task The_public_endpoint_is_rate_limited_per_client()
    {
        await using var h = await RunHarness.StartAsync(sql);
        using var anonymous = h.Factory.CreateClient();

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 121; i++)
        {
            statuses.Add((await anonymous.GetAsync("/api/shared/not-a-token", Ct)).StatusCode);
        }

        Assert.All(statuses.Take(120), s => Assert.Equal(HttpStatusCode.NotFound, s));
        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[120]);
    }

    private sealed record CreatedDto(string Token, string Url, DateTimeOffset CreatedAt);

    private sealed record StatusDto(DateTimeOffset CreatedAt);
}
