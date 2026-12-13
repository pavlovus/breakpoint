using Breakpoint.Api.Data.Entities;
using Breakpoint.Api.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Breakpoint.Api.Data;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options, ICurrentUser currentUser)
    : IdentityDbContext<AppUser, IdentityRole<Guid>, Guid>(options)
{
    /// <summary>Name of the owner isolation filter, for the rare, explicit <c>IgnoreQueryFilters([...])</c>.</summary>
    public const string OwnerFilter = "Owner";

    public DbSet<PlatformSetting> PlatformSettings => Set<PlatformSetting>();

    public DbSet<Project> Projects => Set<Project>();

    public DbSet<Target> Targets => Set<Target>();

    public DbSet<Scenario> Scenarios => Set<Scenario>();

    public DbSet<Run> Runs => Set<Run>();

    public DbSet<RunSecond> RunSeconds => Set<RunSecond>();

    public DbSet<RunSummary> RunSummaries => Set<RunSummary>();

    public DbSet<Agent> Agents => Set<Agent>();

    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    public DbSet<CiToken> CiTokens => Set<CiToken>();

    public DbSet<ShareLink> ShareLinks => Set<ShareLink>();

    /// <summary>
    /// Read by the query filters on every query. EF Core parameterizes a DbContext member, so the
    /// compiled model is shared while each context instance filters by its own caller.
    /// </summary>
    private Guid? CurrentUserId => currentUser.Id;

    protected override void OnModelCreating(ModelBuilder builder)
    {
        // Identity's own table mapping first, then ours (which may refine Identity entities).
        base.OnModelCreating(builder);
        builder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);

        // FR-02 AC2: a user only ever sees their own projects and everything inside them. This is the
        // single place isolation is decided; another user's id simply finds nothing → 404, not 403.
        // Admin access is never implicit: admin endpoints call IgnoreQueryFilters([OwnerFilter]).
        builder.Entity<Project>().HasQueryFilter(OwnerFilter, p => p.OwnerId == CurrentUserId);
        builder.Entity<Target>().HasQueryFilter(OwnerFilter, t => t.Project.OwnerId == CurrentUserId);
        builder.Entity<Scenario>().HasQueryFilter(OwnerFilter, s => s.Project.OwnerId == CurrentUserId);
        builder.Entity<Run>().HasQueryFilter(OwnerFilter, r => r.Project.OwnerId == CurrentUserId);
        builder.Entity<RunSecond>().HasQueryFilter(OwnerFilter, s => s.Run.Project.OwnerId == CurrentUserId);
        builder.Entity<RunSummary>().HasQueryFilter(OwnerFilter, s => s.Run.Project.OwnerId == CurrentUserId);
        builder.Entity<CiToken>().HasQueryFilter(OwnerFilter, t => t.Project.OwnerId == CurrentUserId);
        builder.Entity<ShareLink>().HasQueryFilter(OwnerFilter, l => l.Run.Project.OwnerId == CurrentUserId);
        // Agents and audit entries have no owner: only admin and agent endpoints touch them.
    }
}
