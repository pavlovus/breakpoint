using System.Net;
using Breakpoint.Api.IntegrationTests.Infrastructure;
using Breakpoint.Contracts.Agents;

namespace Breakpoint.Api.IntegrationTests;

/// <summary>The live run view over SignalR (FR-07 AC1/AC2): authentication, the owner check on joining, pushes.</summary>
[Collection(RunHarness.Collection)]
public sealed class LiveRunTests(SqlServerFixture sql)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<CookieContainer> LoginCookiesAsync(RunHarness h, string email)
    {
        var cookies = new CookieContainer();
        using var client = h.Factory.CreateBrowserClient(cookies);
        (await client.LoginAsync(email, ApiFactory.Password)).EnsureSuccessStatusCode();
        return cookies;
    }

    [Fact]
    public async Task The_hub_refuses_anonymous_clients()
    {
        await using var h = await RunHarness.StartAsync(sql);
        using var anonymous = h.Factory.CreateBrowserClient();

        var negotiate = await anonymous.PostAsync("/hubs/runs/negotiate?negotiateVersion=1", null, Ct);
        var socket = await Record.ExceptionAsync(() => HubTestClient.ConnectAsync(h.Factory, cookies: null));

        Assert.Equal(HttpStatusCode.Unauthorized, negotiate.StatusCode);
        Assert.Contains("401", socket?.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_owner_sees_status_changes_and_every_stored_second_live()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var agent = await h.RegisterAgentAsync();
        var run = await h.StartRunAsync();
        await using var hub = await HubTestClient.ConnectAsync(h.Factory, await LoginCookiesAsync(h, h.UserAccount.Email!));

        Assert.Null(await hub.InvokeAsync("JoinRun", run.Id));
        await agent.NextJobAsync();
        var assigned = await hub.NextAsync("RunStatusChanged");
        await agent.StartedAsync(run.Id);
        var running = await hub.NextAsync("RunStatusChanged");
        await agent.MetricsAsync(run.Id, 0, RunHarness.Second(0, requests: 10, latencyMs: 100, activeVirtualUsers: 4), RunHarness.Second(1, requests: 20));
        var first = await hub.NextAsync("RunPoint");
        var second = await hub.NextAsync("RunPoint");
        await h.User.PostAsync($"/api/runs/{run.Id}/cancel", null, Ct);
        var cancelRequested = await hub.NextAsync("RunStatusChanged");
        await agent.FinishedAsync(run.Id, RunEndReason.Cancelled);
        var cancelled = await hub.NextAsync("RunStatusChanged");

        Assert.Equal("Assigned", assigned[0].GetProperty("status").GetString());
        Assert.Equal("Running", running[0].GetProperty("status").GetString());
        Assert.Equal(run.Id, first[0].GetGuid());
        var point = first[1];
        Assert.Equal((0, 4, 20, 100.0), (point.GetProperty("second").GetInt32(), point.GetProperty("activeVirtualUsers").GetInt32(), point.GetProperty("requests").GetInt32(), point.GetProperty("p95Ms").GetDouble()));
        Assert.Equal(2, first[2].GetArrayLength());
        Assert.Equal(10, first[2][1].GetProperty("requests").GetInt32());
        Assert.Equal(1, second[1].GetProperty("second").GetInt32());
        Assert.True(cancelRequested[0].GetProperty("cancelRequested").GetBoolean());
        Assert.Equal(("Cancelled", "Inconclusive"), (cancelled[0].GetProperty("status").GetString(), cancelled[0].GetProperty("verdict").GetString()));
    }

    [Fact]
    public async Task Another_user_cannot_join_a_run_and_gets_nothing_from_it()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var agent = await h.RegisterAgentAsync();
        var run = await h.StartRunAsync();
        var stranger = await h.Factory.CreateUserAsync();
        await using var hub = await HubTestClient.ConnectAsync(h.Factory, await LoginCookiesAsync(h, stranger.Email!));

        var error = await hub.InvokeAsync("JoinRun", run.Id);
        await agent.NextJobAsync();
        await agent.StartedAsync(run.Id);
        await agent.MetricsAsync(run.Id, 0, RunHarness.Second(0));

        Assert.Contains("Run not found.", error, StringComparison.Ordinal);
        Assert.False(await hub.ReceivesAsync("RunPoint", TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public async Task Leaving_a_run_stops_its_pushes()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var agent = await h.RegisterAgentAsync();
        var run = await h.StartRunAsync();
        await using var hub = await HubTestClient.ConnectAsync(h.Factory, await LoginCookiesAsync(h, h.UserAccount.Email!));
        await hub.InvokeAsync("JoinRun", run.Id);

        await hub.InvokeAsync("LeaveRun", run.Id);
        await agent.NextJobAsync();
        await agent.StartedAsync(run.Id);
        await agent.MetricsAsync(run.Id, 0, RunHarness.Second(0));

        Assert.False(await hub.ReceivesAsync("RunPoint", TimeSpan.FromSeconds(1)));
    }
}
