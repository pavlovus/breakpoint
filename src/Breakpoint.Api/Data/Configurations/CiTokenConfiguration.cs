using Breakpoint.Api.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Breakpoint.Api.Data.Configurations;

internal sealed class CiTokenConfiguration : IEntityTypeConfiguration<CiToken>
{
    public void Configure(EntityTypeBuilder<CiToken> builder)
    {
        builder.Property(t => t.Name).HasMaxLength(100);
        builder.Property(t => t.Prefix).HasMaxLength(12).IsFixedLength().IsUnicode(false);
        builder.Property(t => t.SecretHash).HasMaxLength(32).IsFixedLength();
        builder.HasOne(t => t.Project).WithMany().HasForeignKey(t => t.ProjectId).OnDelete(DeleteBehavior.Cascade);
        // The authentication handler finds a token by its prefix (§7.2).
        builder.HasIndex(t => t.Prefix).IsUnique();
        builder.HasIndex(t => new { t.ProjectId, t.CreatedAt });
    }
}
