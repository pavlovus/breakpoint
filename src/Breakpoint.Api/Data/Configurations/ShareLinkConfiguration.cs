using Breakpoint.Api.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Breakpoint.Api.Data.Configurations;

internal sealed class ShareLinkConfiguration : IEntityTypeConfiguration<ShareLink>
{
    public void Configure(EntityTypeBuilder<ShareLink> builder)
    {
        builder.Property(l => l.TokenHash).HasColumnType("binary(32)");
        builder.HasIndex(l => l.TokenHash).IsUnique();
        builder.HasOne(l => l.Run).WithMany().HasForeignKey(l => l.RunId).OnDelete(DeleteBehavior.Cascade);

        // Explicit, so the FK keeps a plain index next to the filtered one below.
        builder.HasIndex(l => l.RunId);

        // ADR-041: one active link per run is a database fact, not a check that two requests could both pass.
        builder.HasIndex(l => l.RunId, "IX_ShareLinks_Active").IsUnique().HasFilter("[RevokedAt] IS NULL");
    }
}
