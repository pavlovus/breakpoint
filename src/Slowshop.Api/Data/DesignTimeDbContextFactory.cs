using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Slowshop.Api.Data;

/// <summary>Lets <c>dotnet ef</c> build the context without running Program.cs (connection given at run time).</summary>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<ShopDbContext>
{
    public ShopDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<ShopDbContext>().UseSqlServer().Options);
}
