var builder = Host.CreateApplicationBuilder(args);

// Type=notify systemd integration: readiness/stopping signals + journald-friendly console logs.
// No-op when not running under systemd (e.g. `dotnet run` on a laptop).
builder.Services.AddSystemd();

// Pull loop, heartbeat and run executor are added in M3 (T3.2).

var host = builder.Build();
await host.RunAsync();
