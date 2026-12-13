using Breakpoint.Api.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Breakpoint.Api.Data.Configurations;

internal sealed class RunConfiguration : IEntityTypeConfiguration<Run>
{
    public void Configure(EntityTypeBuilder<Run> builder)
    {
        builder.Property(r => r.ScenarioName).HasMaxLength(100);
        builder.Property(r => r.TargetOrigin).HasMaxLength(300);
        builder.Property(r => r.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(r => r.Trigger).HasConversion<string>().HasMaxLength(20);
        builder.Property(r => r.FailureReason).HasConversion<string>().HasMaxLength(30);
        builder.Property(r => r.Verdict).HasConversion<string>().HasMaxLength(20);
        builder.Property(r => r.Label).HasMaxLength(100);
        builder.Property(r => r.Error).HasMaxLength(1000);
        builder.Property(r => r.RowVersion).IsRowVersion();
        builder.HasOne(r => r.Project).WithMany().HasForeignKey(r => r.ProjectId).OnDelete(DeleteBehavior.Cascade);
        // NO ACTION: Project → Scenario → Run would be a second cascade path; deleting a scenario nulls the link first.
        builder.HasOne<Scenario>().WithMany().HasForeignKey(r => r.ScenarioId).OnDelete(DeleteBehavior.NoAction);
        builder.HasOne<Agent>().WithMany().HasForeignKey(r => r.AgentId).OnDelete(DeleteBehavior.NoAction);
        builder.HasIndex(r => new { r.ProjectId, r.QueuedAt }).IsDescending(false, true);
        // Queue polling, watchdog and "is this agent busy": small, because terminal runs are filtered out.
        builder.HasIndex(r => new { r.Status, r.QueuedAt })
            .IncludeProperties(r => r.AgentId)
            .HasFilter("[Status] IN (N'Queued', N'Assigned', N'Running')");
        builder.HasIndex(r => new { r.StartedByUserId, r.QueuedAt });
        // Declared, because the filtered index below would otherwise be taken as the FK's index, and it can't serve
        // "all runs of a scenario" (scenario delete, FK checks).
        builder.HasIndex(r => r.ScenarioId);
        // One baseline per scenario, as a database fact (ADR-039). NULLs excluded: SQL Server's unique index would
        // treat every detached run (scenario deleted) as the same key.
        builder.HasIndex(r => r.ScenarioId, "IX_Runs_Baseline")
            .IsUnique()
            .HasFilter("[IsBaseline] = 1 AND [ScenarioId] IS NOT NULL");
        builder.ToTable(t => t.HasCheckConstraint("CK_Runs_ScenarioSnapshot_IsJson", "ISJSON([ScenarioSnapshot]) = 1"));
    }
}

internal sealed class RunSecondConfiguration : IEntityTypeConfiguration<RunSecond>
{
    public void Configure(EntityTypeBuilder<RunSecond> builder)
    {
        // Clustered PK = the natural key: a retried batch overwrites the same rows (idempotent ingestion).
        builder.HasKey(s => new { s.RunId, s.StepIndex, s.Second });
        builder.HasOne(s => s.Run).WithMany().HasForeignKey(s => s.RunId).OnDelete(DeleteBehavior.Cascade);
        builder.ToTable(t => t.HasCheckConstraint("CK_RunSeconds_StatusCodes_IsJson", "ISJSON([StatusCodes]) = 1"));
    }
}

internal sealed class RunSummaryConfiguration : IEntityTypeConfiguration<RunSummary>
{
    public void Configure(EntityTypeBuilder<RunSummary> builder)
    {
        builder.HasKey(s => s.RunId);
        builder.HasOne(s => s.Run).WithOne().HasForeignKey<RunSummary>(s => s.RunId).OnDelete(DeleteBehavior.Cascade);
        builder.ToTable(t => t.HasCheckConstraint("CK_RunSummaries_Summary_IsJson", "ISJSON([Summary]) = 1"));
    }
}

internal sealed class AgentConfiguration : IEntityTypeConfiguration<Agent>
{
    public void Configure(EntityTypeBuilder<Agent> builder)
    {
        builder.Property(a => a.Name).HasMaxLength(100);
        builder.Property(a => a.Region).HasMaxLength(50);
        builder.Property(a => a.SecretHash).HasMaxLength(32).IsFixedLength();
        builder.Property(a => a.Version).HasMaxLength(50);
        builder.HasIndex(a => a.Name).IsUnique();
    }
}

internal sealed class AuditEntryConfiguration : IEntityTypeConfiguration<AuditEntry>
{
    public void Configure(EntityTypeBuilder<AuditEntry> builder)
    {
        builder.Property(a => a.Action).HasMaxLength(50);
        builder.Property(a => a.EntityType).HasMaxLength(50);
        builder.Property(a => a.EntityId).HasMaxLength(50);
        builder.HasIndex(a => a.At).IsDescending();
        builder.ToTable(t => t.HasCheckConstraint("CK_AuditEntries_Details_IsJson", "ISJSON([Details]) = 1"));
    }
}
