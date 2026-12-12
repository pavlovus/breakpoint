using Breakpoint.Api.Data;
using Breakpoint.Api.Infrastructure;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Testcontainers.MsSql;

[assembly: AssemblyFixture(typeof(Breakpoint.Api.IntegrationTests.Infrastructure.SqlServerFixture))]

namespace Breakpoint.Api.IntegrationTests.Infrastructure;

/// <summary>
/// One real SQL Server container per test run (no EF mocking, §18). The schema is created with the
/// real migrations, so a broken migration fails the tests.
/// </summary>
public sealed class SqlServerFixture : IAsyncLifetime
{
    private readonly MsSqlContainer _container = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();

    public string ConnectionString { get; private set; } = string.Empty;

    /// <summary>
    /// A second database for the run tests: the run queue is global (any agent may claim any queued run, the
    /// watchdog sweeps every run, the kill switch is platform-wide), so they must not share one with the
    /// tests that run in parallel. They run one at a time in <see cref="RunHarness.Collection"/>.
    /// </summary>
    public string RunsConnectionString { get; private set; } = string.Empty;

    public async ValueTask InitializeAsync()
    {
        await _container.StartAsync();
        ConnectionString = Catalog("breakpoint");
        RunsConnectionString = Catalog("breakpoint_runs");
        await Task.WhenAll(MigrateAsync(ConnectionString), MigrateAsync(RunsConnectionString));
    }

    private string Catalog(string name) =>
        new SqlConnectionStringBuilder(_container.GetConnectionString()) { InitialCatalog = name }.ConnectionString;

    private static async Task MigrateAsync(string connectionString)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlServer(connectionString).Options;
        await using var db = new AppDbContext(options, NoCurrentUser.Instance);
        await db.Database.MigrateAsync();
    }

    public ValueTask DisposeAsync() => _container.DisposeAsync();
}
