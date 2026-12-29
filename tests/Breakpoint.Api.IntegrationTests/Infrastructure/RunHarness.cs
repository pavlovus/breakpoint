using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Breakpoint.Api.Data;
using Breakpoint.Api.Data.Entities;
using Breakpoint.Api.Features.Runs;
using Breakpoint.Contracts.Agents;
using Breakpoint.Engine.Metrics;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Breakpoint.Api.IntegrationTests.Infrastructure;

/// <summary>
/// A user with a project, a verified local target (served by a <see cref="FakeTargetServer"/>) and a scenario,
/// an admin, and helpers to register agents and speak the agent protocol. The watchdog loop is off
/// (sweep by hand with <see cref="Clock"/>); the agents' long poll is 1 s. Starting one empties the run
/// tables and turns the kill switch off, so each test sees only its own runs and agents.
/// </summary>
public sealed class RunHarness : IAsyncDisposable
{
    /// <summary>The run tests share <see cref="SqlServerFixture.RunsConnectionString"/> and run one at a time.</summary>
    public const string Collection = "runs";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private RunHarness(ApiFactory factory, FakeTargetServer site, TestClock clock)
    {
        Factory = factory;
        Site = site;
        Clock = clock;
    }

    public ApiFactory Factory { get; }

    public FakeTargetServer Site { get; }

    public TestClock Clock { get; }

    /// <summary>Every log entry of the API, with its structured values.</summary>
    public CapturingLoggerProvider Logs { get; private init; } = null!;

    private string _verificationFile = string.Empty;

    public HttpClient User { get; private set; } = null!;

    public AppUser UserAccount { get; private set; } = null!;

    public HttpClient Admin { get; private set; } = null!;

    public Guid ProjectId { get; private set; }

    public Guid TargetId { get; private set; }

    public Guid ScenarioId { get; private set; }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<RunHarness> StartAsync(
        SqlServerFixture sql, IReadOnlyDictionary<string, string?>? settings = null, Action<IServiceCollection>? services = null)
    {
        await ResetAsync(sql.RunsConnectionString);
        var connectionString = sql.RunsConnectionString;
        var site = await FakeTargetServer.StartAsync();
        var clock = new TestClock();
        var all = ApiFactory.LocalTargetSettings(site.Port);
        all["Agents:LongPollSeconds"] = "1";
        all["Runs:WatchdogEnabled"] = "false";
        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
        {
            all[key] = value;
        }

        var logs = new CapturingLoggerProvider();
        var factory = new ApiFactory(connectionString, all, s =>
        {
            s.AddSingleton<TimeProvider>(clock);
            s.AddSingleton<ILoggerProvider>(logs);
            services?.Invoke(s);
        });
        var harness = new RunHarness(factory, site, clock) { Logs = logs };
        (harness.User, harness.UserAccount) = await factory.LoginAsNewUserAsync();
        (harness.Admin, _) = await factory.LoginAsNewUserAsync(Roles.Admin);

        await harness.SetUpProjectAsync();
        return harness;
    }

    /// <summary>A project of <see cref="User"/> with a verified target and a scenario; the harness then points at them.</summary>
    public async Task SetUpProjectAsync()
    {
        ProjectId = await TargetsTests.CreateProjectAsync(User);
        var target = await TargetsTests.CreateTargetAsync(User, ProjectId, Site.HttpOrigin);
        TargetId = target.Id;
        _verificationFile = target.Verification.FileContent;
        Site.ServeVerificationFile(target.Verification.FileContent);
        (await User.PostAsync($"/api/targets/{target.Id}/verify", null, Ct)).EnsureSuccessStatusCode();
        ScenarioId = await CreateScenarioAsync();
    }

    /// <summary>A new session of <see cref="User"/>, for tests that moved the clock beyond the first one's end.</summary>
    public async Task<HttpClient> LoginAgainAsync()
    {
        var client = Factory.CreateBrowserClient();
        (await client.LoginAsync(UserAccount.Email!, ApiFactory.Password)).EnsureSuccessStatusCode();
        return client;
    }

    /// <summary>What the target site answers, beside the verification file (which keeps the target verified).</summary>
    public void ServeSite(RequestDelegate site) => Site.ServeVerificationFile(_verificationFile, site);

    private static async Task ResetAsync(string connectionString)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            DELETE FROM [RunSeconds]; DELETE FROM [Runs]; DELETE FROM [Agents]; DELETE FROM [AuditEntries];
            DELETE FROM [PlatformSettings] WHERE [Key] = 'KillSwitch';
            """;
        await command.ExecuteNonQueryAsync(Ct);
    }

    /// <summary>Two steps; by default a 10 s ramp to <paramref name="virtualUsers"/> + 20 s hold = 30 s planned.</summary>
    public async Task<Guid> CreateScenarioAsync(int virtualUsers = 10, int rampSeconds = 10, int holdSeconds = 20, Guid? targetId = null)
    {
        var response = await User.PostAsJsonAsync($"/api/projects/{ProjectId}/scenarios", new
        {
            name = "Browse " + Guid.NewGuid().ToString("N")[..6],
            targetId = targetId ?? TargetId,
            definition = new
            {
                steps = new object[] { new { name = "List", method = "GET", path = "/api/products" }, new { name = "Search", method = "GET", path = "/api/search?q=x" } },
                stages = new object[] { new { durationSeconds = rampSeconds, targetVirtualUsers = virtualUsers }, new { durationSeconds = holdSeconds, targetVirtualUsers = virtualUsers } },
                thresholds = new { p95LatencyMs = 500 },
            },
        }, Ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<IdDto>(Ct))!.Id;
    }

    public Task<HttpResponseMessage> StartRunResponseAsync(Guid? scenarioId = null, string? label = null) =>
        User.PostAsJsonAsync($"/api/scenarios/{scenarioId ?? ScenarioId}/runs", new { label }, Ct);

    public async Task<RunDto> StartRunAsync(Guid? scenarioId = null)
    {
        var response = await StartRunResponseAsync(scenarioId);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<RunDto>(Json, Ct))!;
    }

    public async Task<RunDto> GetRunAsync(Guid runId) => (await User.GetFromJsonAsync<RunDto>($"/api/runs/{runId}", Json, Ct))!;

    /// <summary>Registers an agent through the admin API and returns a client that authenticates as it.</summary>
    public async Task<AgentClient> RegisterAgentAsync(string? name = null)
    {
        var response = await Admin.PostAsJsonAsync("/api/admin/agents", new { name = name ?? "agent-" + Guid.NewGuid().ToString("N")[..8], region = "local" }, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var credentials = (await response.Content.ReadFromJsonAsync<CredentialsDto>(Json, Ct))!;
        return new AgentClient(credentials.Agent.Id, credentials.Secret, CreateAgentHttpClient(credentials.Agent.Id, credentials.Secret));
    }

    public HttpClient CreateAgentHttpClient(Guid agentId, string secret)
    {
        var client = Factory.CreateDefaultClient(new Uri("https://localhost"));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Agent", $"{agentId}.{secret}");
        return client;
    }

    /// <summary>Sweeps once, like the background watchdog would.</summary>
    public async Task<int> SweepAsync()
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<RunWatchdog>().SweepAsync(Ct);
    }

    public async Task<T> WithDbAsync<T>(Func<AppDbContext, Task<T>> action)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    /// <summary>One second of both steps: <paramref name="requests"/> successful requests of <paramref name="latencyMs"/> each.</summary>
    public static StepSecond[] Second(int second, int requests = 10, long latencyMs = 100, int activeVirtualUsers = 5, int steps = 2) =>
        [.. Enumerable.Range(0, steps).Select(step =>
        {
            var histogram = new LatencyHistogram();
            for (var i = 0; i < requests; i++)
            {
                histogram.Record(latencyMs * 1000);
            }

            return new StepSecond
            {
                Second = second,
                StepIndex = step,
                ActiveVirtualUsers = activeVirtualUsers,
                Requests = requests,
                Successes = requests,
                StatusCodes = requests == 0 ? new Dictionary<int, int>() : new Dictionary<int, int> { [200] = requests },
                Histogram = histogram.Encode(),
            };
        })];

    public async ValueTask DisposeAsync()
    {
        User.Dispose();
        Admin.Dispose();
        await Factory.DisposeAsync();
        await Site.DisposeAsync();
    }

    public sealed record AgentClient(Guid Id, string Secret, HttpClient Http)
    {
        private static CancellationToken Ct => TestContext.Current.CancellationToken;

        public Task<HttpResponseMessage> NextAsync() => Http.PostAsync("/api/agent/jobs/next", null, Ct);

        public async Task<AgentJob?> NextJobAsync()
        {
            var response = await NextAsync();
            response.EnsureSuccessStatusCode();
            return response.StatusCode == HttpStatusCode.NoContent ? null : await response.Content.ReadFromJsonAsync<AgentJob>(Json, Ct);
        }

        public Task<HttpResponseMessage> StartedAsync(Guid runId) => Http.PostAsync($"/api/agent/runs/{runId}/started", null, Ct);

        public Task<HttpResponseMessage> MetricsAsync(Guid runId, long sequence, params StepSecond[][] seconds) =>
            Http.PostAsJsonAsync($"/api/agent/runs/{runId}/metrics", new MetricsBatch(sequence, [.. seconds.SelectMany(s => s)], 10), Json, Ct);

        public async Task<bool> ContinueAsync(HttpResponseMessage response)
        {
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<ContinueResponse>(Json, Ct))!.Continue;
        }

        public Task<HttpResponseMessage> FinishedAsync(Guid runId, RunEndReason reason, string? error = null) =>
            Http.PostAsJsonAsync($"/api/agent/runs/{runId}/finished", new RunFinishedRequest(reason, error, false), Json, Ct);
    }

    public sealed record IdDto(Guid Id);

    public sealed record RunDto(
        Guid Id, Guid? ScenarioId, string ScenarioName, string TargetOrigin, string Status, bool CancelRequested, string? Label,
        DateTimeOffset? StartedAt, DateTimeOffset? EndedAt, int PlannedDurationSeconds, int PeakVirtualUsers, string? FailureReason, string? Error,
        string? Verdict = null, string? Trigger = null);

    public sealed record AgentDto(Guid Id, string Name, bool IsEnabled, bool Online, string? Version, Guid? CurrentRunId);

    public sealed record CredentialsDto(AgentDto Agent, string Secret, string EnvFile, string AuthorizationHeader);

    public sealed record PointDto(int Second, int ActiveVirtualUsers, int Requests, int Errors, double ErrorRatePercent, double P50Ms, double P95Ms, double P99Ms, double MaxMs);
}
