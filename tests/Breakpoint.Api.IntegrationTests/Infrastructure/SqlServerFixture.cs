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

    public async ValueTask InitializeAsync()
    {
        await _container.StartAsync();
        ConnectionString = new SqlConnectionStringBuilder(_container.GetConnectionString())
        {
            InitialCatalog = "breakpoint",
        }.ConnectionString;

        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlServer(ConnectionString).Options;
        await using var db = new AppDbContext(options, NoCurrentUser.Instance);
        await db.Database.MigrateAsync();
    }

    public ValueTask DisposeAsync() => _container.DisposeAsync();
}
