using Breakpoint.Api.Data.Entities;
using Breakpoint.Api.Features.Targets;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Breakpoint.Api.Data.Configurations;

internal sealed class TargetConfiguration : IEntityTypeConfiguration<Target>
{
    public void Configure(EntityTypeBuilder<Target> builder)
    {
        builder.Property(t => t.Origin).HasMaxLength(300);
        builder.Property(t => t.VerificationToken).HasMaxLength(100);
        builder.Property(t => t.VerificationMethod).HasConversion<string>().HasMaxLength(20);
        builder.Property(t => t.LastVerificationError).HasMaxLength(500);
        builder.Property(t => t.AppInsightsResourceId).HasMaxLength(AppInsights.MaxResourceIdLength);
        builder.HasOne(t => t.Project).WithMany().HasForeignKey(t => t.ProjectId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(t => new { t.ProjectId, t.Origin }).IsUnique();
    }
}
