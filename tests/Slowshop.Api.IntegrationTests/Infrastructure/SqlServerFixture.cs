using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Slowshop.Api.Data;
using Testcontainers.MsSql;

[assembly: AssemblyFixture(typeof(Slowshop.Api.IntegrationTests.Infrastructure.SqlServerFixture))]

namespace Slowshop.Api.IntegrationTests.Infrastructure;

/// <summary>Real SQL Server with the real migrations, including the 10 000-product seed.</summary>
public sealed class SqlServerFixture : IAsyncLifetime
{
    private readonly MsSqlContainer _container = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();

    public string ConnectionString { get; private set; } = string.Empty;

    public async ValueTask InitializeAsync()
    {
        await _container.StartAsync();
        ConnectionString = new SqlConnectionStringBuilder(_container.GetConnectionString())
        {
            InitialCatalog = "slowshop",
        }.ConnectionString;

        var options = new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer(ConnectionString).Options;
        await using var db = new ShopDbContext(options);
        await db.Database.MigrateAsync();
    }

    public ValueTask DisposeAsync() => _container.DisposeAsync();
}
