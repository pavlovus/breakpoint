extern alias agent;

using System.Net.Http.Json;
using System.Text.Json;
using Breakpoint.Api.IntegrationTests.Infrastructure;
using Breakpoint.Contracts;
using Breakpoint.Engine.Execution;
using Breakpoint.Engine.Safety;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using AgentOptions = agent::Breakpoint.Agent.AgentOptions;
using AgentStatus = agent::Breakpoint.Agent.AgentStatus;
using AgentTelemetry = agent::Breakpoint.Agent.AgentTelemetry;
using ControlPlaneClient = agent::Breakpoint.Agent.ControlPlaneClient;
using RunExecutor = agent::Breakpoint.Agent.RunExecutor;
using OptionsFactory = Microsoft.Extensions.Options.Options;

namespace Breakpoint.Api.IntegrationTests;

/// <summary>
/// The real agent (claim, engine, metrics, finish) against the real control plane in memory and a local
/// target: proves both sides of the protocol agree, which the one-sided tests cannot.
/// </summary>
[Collection(RunHarness.Collection)]
public sealed class EndToEndRunTests(SqlServerFixture sql)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_run_started_in_the_ui_is_executed_by_the_agent_and_charted()
    {
        await using var h = await RunHarness.StartAsync(sql);
        h.ServeSite(context => context.Request.Path.StartsWithSegments("/api/search")
            ? Task.FromResult(context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable)
            : context.Response.WriteAsync("ok", Ct));
        var scenario = await h.CreateScenarioAsync(virtualUsers: 2, rampSeconds: 1, holdSeconds: 2);
        var registered = await h.RegisterAgentAsync();
        var (executor, client) = CreateAgent(h, registered);
        var run = await h.StartRunAsync(scenario);

        var job = await client.NextJobAsync(Ct);
        await executor.ExecuteAsync(job!, Ct);
        var ended = await h.GetRunAsync(run.Id);
        var whole = await h.User.GetFromJsonAsync<List<RunHarness.PointDto>>($"/api/runs/{run.Id}/series", RunHarness.Json, Ct);
        var search = await h.User.GetFromJsonAsync<List<RunHarness.PointDto>>($"/api/runs/{run.Id}/series?stepIndex=1", RunHarness.Json, Ct);
        var storedAtFinish = await h.WithDbAsync(db => db.RunSummaries.IgnoreQueryFilters().AnyAsync(s => s.RunId == run.Id, Ct));
        using var report = JsonDocument.Parse(await h.User.GetStringAsync($"/api/runs/{run.Id}/report", Ct));
        var summary = report.RootElement.GetProperty("summary");
        var error = Assert.Single(summary.GetProperty("errors").EnumerateArray());

        Assert.Equal(run.Id, job!.RunId);
        Assert.Equal("Completed", ended.Status);
        Assert.InRange(whole!.Count, 3, 4);
        Assert.True(whole.Sum(p => p.Requests) > 20);
        Assert.Equal(search!.Sum(p => p.Requests), search!.Sum(p => p.Errors)); // every /api/search answered 503
        Assert.Contains(h.Site.RequestedPaths, p => p == "/api/products");
        Assert.True(storedAtFinish); // the agent's "finished" built the report, not the first read
        Assert.NotNull(ended.Verdict);
        Assert.Equal(whole.Sum(p => p.Requests), summary.GetProperty("overall").GetProperty("requests").GetInt64());
        Assert.Equal(("Search", 503, (long)search!.Sum(p => p.Errors)),
            (error.GetProperty("stepName").GetString(), error.GetProperty("statusCode").GetInt32(), error.GetProperty("count").GetInt64()));
    }

    [Fact]
    public async Task A_cancel_in_the_ui_stops_the_agent_within_seconds()
    {
        await using var h = await RunHarness.StartAsync(sql);
        h.ServeSite(context => context.Response.WriteAsync("ok", Ct));
        var registered = await h.RegisterAgentAsync();
        var (executor, client) = CreateAgent(h, registered);
        var run = await h.StartRunAsync(); // 30 s planned

        var job = await client.NextJobAsync(Ct);
        var execution = executor.ExecuteAsync(job!, Ct);
        await Task.Delay(TimeSpan.FromSeconds(2), Ct);
        (await h.User.PostAsync($"/api/runs/{run.Id}/cancel", null, Ct)).EnsureSuccessStatusCode();
        await execution.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal("Cancelled", (await h.GetRunAsync(run.Id)).Status);
    }

    private static (RunExecutor Executor, ControlPlaneClient Client) CreateAgent(RunHarness h, RunHarness.AgentClient registered)
    {
        var options = new AgentOptions
        {
            ControlPlaneUrl = new Uri("https://localhost/"),
            Id = registered.Id,
            Secret = registered.Secret,
            AllowLoopbackTargets = true,
            StateFilePath = Path.Combine(Path.GetTempPath(), $"bp-e2e-state-{Guid.NewGuid():N}"),
        };
        var http = h.Factory.CreateDefaultClient(options.ControlPlaneUrl);
        ControlPlaneClient.Configure(http, options);
        var client = new ControlPlaneClient(http);
        var executor = new RunExecutor(
            client,
            new LoadRunner(AddressGuard.PublicOrLoopback),
            new AgentStatus(options),
            new AgentTelemetry(h.Factory.Services.GetRequiredService<System.Diagnostics.Metrics.IMeterFactory>()),
            OptionsFactory.Create(options),
            OptionsFactory.Create(SafetyLimits.Default),
            TimeProvider.System,
            NullLogger<RunExecutor>.Instance);
        return (executor, client);
    }

    [Fact]
    public async Task An_open_model_run_reports_its_load_as_new_users_per_second()
    {
        await using var h = await RunHarness.StartAsync(sql);
        h.ServeSite(context => context.Response.WriteAsync("ok", Ct));
        var created = await h.User.PostAsJsonAsync($"/api/projects/{h.ProjectId}/scenarios", new
        {
            name = "Open",
            targetId = h.TargetId,
            definition = new
            {
                loadModel = "Open",
                steps = new[] { new { name = "List", method = "GET", path = "/api/products" } },
                stages = new[] { new { durationSeconds = 1, targetArrivalsPerSecond = 20 }, new { durationSeconds = 5, targetArrivalsPerSecond = 20 } },
            },
        }, Ct);
        created.EnsureSuccessStatusCode();
        var (executor, client) = CreateAgent(h, await h.RegisterAgentAsync());
        var run = await h.StartRunAsync((await created.Content.ReadFromJsonAsync<RunHarness.IdDto>(Ct))!.Id);

        await executor.ExecuteAsync((await client.NextJobAsync(Ct))!, Ct);
        using var stored = JsonDocument.Parse(await h.User.GetStringAsync($"/api/runs/{run.Id}", Ct));
        using var report = JsonDocument.Parse(await h.User.GetStringAsync($"/api/runs/{run.Id}/report", Ct));
        var summary = report.RootElement.GetProperty("summary");

        Assert.Equal("Completed", stored.RootElement.GetProperty("status").GetString());
        Assert.Equal((20, 0), (stored.RootElement.GetProperty("peakArrivalsPerSecond").GetInt32(), stored.RootElement.GetProperty("peakVirtualUsers").GetInt32()));
        Assert.Equal("Open", summary.GetProperty("loadModel").GetString());
        Assert.InRange(summary.GetProperty("arrivals").GetProperty("served").GetInt64(), 105, 110);
        Assert.Contains("new users/s", summary.GetProperty("sentence").GetString(), StringComparison.Ordinal);
    }
}
