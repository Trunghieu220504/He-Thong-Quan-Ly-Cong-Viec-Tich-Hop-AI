using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaskManagement.Domain.Entities;

namespace TaskManagement.Infrastructure.Persistence.Configurations;

internal sealed class TaskAttachmentConfiguration : IEntityTypeConfiguration<TaskAttachment>
{
    public void Configure(EntityTypeBuilder<TaskAttachment> builder)
    {
        builder.ToTable("task_attachments");
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).ValueGeneratedNever();
        builder.Property(row => row.FileName).HasMaxLength(TaskAttachment.MaxFileNameLength);
        builder.Property(row => row.ContentType).HasMaxLength(32);
        builder.Property(row => row.State).IsConcurrencyToken();
        builder.HasIndex(row => new { row.TaskId, row.State, row.CreatedAtUtc, row.Id });
        builder.HasIndex(row => new { row.State, row.CreatedAtUtc });
        builder.HasOne<ProjectTask>().WithMany().HasForeignKey(row => row.TaskId).OnDelete(DeleteBehavior.Restrict);
    }
}
