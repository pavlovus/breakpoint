using Breakpoint.Agent;
using Breakpoint.Contracts;
using Breakpoint.Engine.Execution;
using Breakpoint.Engine.Safety;
using Microsoft.Extensions.Options;

var builder = Host.CreateApplicationBuilder(args);

// Type=notify systemd integration: readiness/stopping signals + journald-friendly console logs.
// No-op when not running under systemd (e.g. `dotnet run` on a laptop).
builder.Services.AddSystemd();

var agentOptions = builder.Configuration.GetSection(AgentOptions.Section).Get<AgentOptions>() ?? new AgentOptions();
var problems = agentOptions.Validate(builder.Environment.IsDevelopment()).ToList();
if (problems.Count > 0)
{
    // Fail fast: systemd shows the reason in `systemctl status` / journalctl.
    throw new InvalidOperationException("Invalid agent configuration: " + string.Join(" ", problems));
}

builder.Services.AddSingleton(Options.Create(agentOptions));
// Local caps (FR-06 AC7): the agent never exceeds these, whatever a job asks for.
builder.Services.Configure<SafetyLimits>(builder.Configuration.GetSection(SafetyLimits.Section));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(new AgentStatus(agentOptions));
builder.Services.AddSingleton(new LoadRunner(agentOptions.AllowLoopbackTargets ? AddressGuard.PublicOrLoopback : AddressGuard.PublicOnly));
// One long-lived HttpClient (no IHttpClientFactory package needed): pooled connections are recycled every
// few minutes so a DNS change of the control plane is picked up.
builder.Services.AddSingleton(_ =>
{
    var http = new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) });
    ControlPlaneClient.Configure(http, agentOptions);
    return new ControlPlaneClient(http);
});
builder.AddAgentTelemetry();
builder.Services.AddSingleton<RunExecutor>();
builder.Services.AddHostedService<AgentWorker>();
builder.Services.AddHostedService<HeartbeatService>();
// Room to deliver the last metrics and the finish report when systemd stops the service mid-run.
builder.Services.Configure<HostOptions>(host => host.ShutdownTimeout = TimeSpan.FromSeconds(45));

var host = builder.Build();
await host.RunAsync();
