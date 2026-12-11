using Breakpoint.Api.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Breakpoint.Api.Data;

/// <summary>
/// Used by <c>dotnet ef</c> (migrations, bundles) so the tools never run Program.cs, which requires
/// real configuration. The connection string is supplied at execution time (<c>--connection</c>).
/// </summary>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseSqlServer().Options, NoCurrentUser.Instance);
}
