using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaskManagement.Domain.Entities;

namespace TaskManagement.Infrastructure.Persistence.Configurations;

internal sealed class TaskAuditEntryConfiguration : IEntityTypeConfiguration<TaskAuditEntry>
{
    public void Configure(EntityTypeBuilder<TaskAuditEntry> builder)
    {
        builder.ToTable("task_audit_entries");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.TaskId).IsRequired();
        builder.Property(x => x.ActorId).IsRequired();
        builder.Property(x => x.Action).HasMaxLength(100).IsRequired();
        builder.Property(x => x.BeforeValue).HasMaxLength(8000);
        builder.Property(x => x.AfterValue).HasMaxLength(8000);
        builder.Property(x => x.CreatedAtUtc).IsRequired();
        builder.HasIndex(x => new { x.TaskId, x.CreatedAtUtc });
    }
}
