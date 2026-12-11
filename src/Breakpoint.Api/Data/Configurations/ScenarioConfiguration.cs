using Breakpoint.Api.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Breakpoint.Api.Data.Configurations;

internal sealed class ScenarioConfiguration : IEntityTypeConfiguration<Scenario>
{
    public void Configure(EntityTypeBuilder<Scenario> builder)
    {
        builder.Property(s => s.Name).HasMaxLength(100);
        builder.Property(s => s.Definition);
        builder.Property(s => s.RowVersion).IsRowVersion();
        builder.HasOne(s => s.Project).WithMany().HasForeignKey(s => s.ProjectId).OnDelete(DeleteBehavior.Cascade);
        // NO ACTION: SQL Server forbids a second cascade path (Project → Target → Scenario), and a target
        // with scenarios should not vanish silently anyway (the API answers 409).
        builder.HasOne(s => s.Target).WithMany().HasForeignKey(s => s.TargetId).OnDelete(DeleteBehavior.NoAction);
        builder.HasIndex(s => new { s.ProjectId, s.UpdatedAt });
        builder.ToTable(t => t.HasCheckConstraint("CK_Scenarios_Definition_IsJson", "ISJSON([Definition]) = 1"));
    }
}
