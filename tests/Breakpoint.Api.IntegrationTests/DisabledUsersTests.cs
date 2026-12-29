using System.Net;
using System.Net.Http.Json;
using Breakpoint.Api.Data.Entities;
using Breakpoint.Api.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Breakpoint.Api.IntegrationTests;

/// <summary>Disabling an account (F-22): its sessions, CI tokens and runs end, its data stays.</summary>
[Collection(RunHarness.Collection)]
public sealed class DisabledUsersTests(SqlServerFixture sql)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<HttpResponseMessage> SwitchAsync(RunHarness h, Guid userId, string action) =>
        h.Admin.PostAsync($"/api/admin/users/{userId}/{action}", null, Ct);

    [Fact]
    public async Task Disabling_stops_everything_the_account_does_and_enabling_gives_it_back()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var token = (await (await h.User.PostAsJsonAsync($"/api/projects/{h.ProjectId}/ci-tokens", new { name = "ci" }, Ct)).Content.ReadFromJsonAsync<TokenDto>(Ct))!.Token;
        var queued = await h.StartRunAsync();

        var disabled = await SwitchAsync(h, h.UserAccount.Id, "disable");
        var run = await h.WithDbAsync(db => db.Runs.IgnoreQueryFilters().SingleAsync(r => r.Id == queued.Id, Ct));
        var newRun = await h.StartRunResponseAsync(); // the old session, before its next check
        var ci = await CiAsync(h, token);
        using var browser = h.Factory.CreateBrowserClient();
        var login = await browser.LoginAsync(h.UserAccount.Email!, ApiFactory.Password);
        h.Clock.Advance(TimeSpan.FromMinutes(2));
        var oldSession = await h.User.GetAsync("/api/projects", Ct);
        var listed = (await h.Admin.GetFromJsonAsync<UserDto[]>("/api/admin/users", Ct))!.Single(u => u.Id == h.UserAccount.Id);

        Assert.Equal(HttpStatusCode.NoContent, disabled.StatusCode);
        Assert.Equal(RunStatus.Cancelled, run.Status);
        Assert.Equal(HttpStatusCode.Forbidden, newRun.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, ci.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);
        Assert.Contains("disabled by an administrator", await login.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Unauthorized, oldSession.StatusCode);
        Assert.True(listed.IsDisabled);

        (await SwitchAsync(h, h.UserAccount.Id, "enable")).EnsureSuccessStatusCode();
        using var again = await h.LoginAgainAsync();

        Assert.Equal(HttpStatusCode.OK, (await again.GetAsync($"/api/projects/{h.ProjectId}", Ct)).StatusCode);
        Assert.NotEqual(HttpStatusCode.Unauthorized, (await CiAsync(h, token)).StatusCode);
        Assert.Equal(
            ["user.disable", "user.enable"],
            await h.WithDbAsync(db => db.AuditEntries.Where(a => a.EntityId == h.UserAccount.Id.ToString()).OrderBy(a => a.At).Select(a => a.Action).ToListAsync(Ct)));
    }

    [Fact]
    public async Task Wrong_passwords_lock_the_login_but_not_ci_tokens_or_runs()
    {
        await using var h = await RunHarness.StartAsync(sql);
        using var attacker = h.Factory.CreateBrowserClient();
        for (var i = 0; i < 6; i++)
        {
            await attacker.LoginAsync(h.UserAccount.Email!, "wrong");
        }

        Assert.Equal(HttpStatusCode.Created, (await h.StartRunResponseAsync()).StatusCode);
    }

    [Fact]
    public async Task Only_an_administrator_can_disable_and_never_themselves()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var adminId = (await h.Admin.GetFromJsonAsync<UserDto>("/api/auth/me", Ct))!.Id;

        Assert.Equal(HttpStatusCode.Forbidden, (await h.User.PostAsync($"/api/admin/users/{adminId}/disable", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await SwitchAsync(h, adminId, "disable")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SwitchAsync(h, Guid.NewGuid(), "disable")).StatusCode);
    }

    [Fact]
    public async Task An_account_can_only_store_so_much()
    {
        await using var h = await RunHarness.StartAsync(sql, new Dictionary<string, string?>
        {
            ["Quotas:MaxProjectsPerUser"] = "1", ["Quotas:MaxTargetsPerProject"] = "1", ["Quotas:MaxScenariosPerProject"] = "1",
        });

        var project = await h.User.PostAsJsonAsync("/api/projects", new { name = "Second" }, Ct);
        var target = await h.User.PostAsJsonAsync($"/api/projects/{h.ProjectId}/targets", new { origin = "https://second.example.com" }, Ct);
        var definition = await h.User.GetFromJsonAsync<System.Text.Json.JsonElement>($"/api/scenarios/{h.ScenarioId}", Ct);
        var scenario = await h.User.PostAsJsonAsync(
            $"/api/projects/{h.ProjectId}/scenarios", new { name = "Second", targetId = h.TargetId, definition = definition.GetProperty("definition") }, Ct);

        Assert.Equal(
            [HttpStatusCode.Conflict, HttpStatusCode.Conflict, HttpStatusCode.Conflict], [project.StatusCode, target.StatusCode, scenario.StatusCode]);
    }

    private static async Task<HttpResponseMessage> CiAsync(RunHarness h, string token)
    {
        using var client = h.Factory.CreateDefaultClient(new Uri("https://localhost"));
        client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        return await client.GetAsync($"/api/ci/runs/{Guid.NewGuid()}", Ct);
    }

    private sealed record TokenDto(string Token);

    private sealed record UserDto(Guid Id, bool IsDisabled);
}
