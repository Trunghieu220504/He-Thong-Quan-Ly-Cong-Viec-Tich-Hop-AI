using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TaskManagement.Domain.Entities;

namespace TaskManagement.Infrastructure.Persistence.Configurations;

internal sealed class ProjectTaskConfiguration : IEntityTypeConfiguration<ProjectTask>
{
    public void Configure(EntityTypeBuilder<ProjectTask> builder)
    {
        builder.ToTable("tasks");
        builder.HasKey(t => t.Id);
        builder.Property(t => t.Id).ValueGeneratedNever();

        // ProjectId, AssigneeId, CreatedBy chỉ là Guid tham chiếu: không FK sang schema của module khác.
        builder.Property(t => t.ProjectId).IsRequired();
        builder.HasOne<ProjectTask>().WithMany().HasForeignKey(t => t.ParentTaskId).OnDelete(DeleteBehavior.Restrict);
        builder.Property(t => t.Title).HasMaxLength(ProjectTask.TitleMaxLength).IsRequired();
        builder.Property(t => t.Description).HasMaxLength(ProjectTask.DescriptionMaxLength);
        builder.Property(t => t.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(t => t.Priority).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(t => t.AssigneeId);
        builder.Property(t => t.DueDate);
        builder.Property(t => t.EstimatedHours);
        builder.Property(t => t.ProgressPercent).HasDefaultValue(0);
        builder.Ignore(t => t.Subtasks);
        builder.Property(t => t.ChecklistJson).HasDefaultValue("[]").IsRequired();
        builder.Property(t => t.LabelsCsv).HasMaxLength(2000).HasDefaultValue(string.Empty).IsRequired();
        builder.Property(t => t.CreatedBy).IsRequired();
        builder.Property(t => t.CreatedAt).IsRequired();
        builder.Property(t => t.UpdatedAt);
        builder.Property(t => t.IsDeleted).HasDefaultValue(false).IsRequired();
        builder.Property(t => t.DeletedAt);
        builder.Property(t => t.DeletedBy);

        // Task đã xóa mềm bị ẩn khỏi mọi truy vấn (API, thống kê, Sprints, Dashboard, RiskAI) trừ khi gọi IgnoreQueryFilters.
        builder.HasQueryFilter(t => !t.IsDeleted);

        // Token đồng thời: UPDATE ... WHERE Version = <đã đọc>. Hai lần lưu cùng đọc một phiên bản thì lần sau
        // không khớp dòng nào và EF ném DbUpdateConcurrencyException. Dòng cũ lấy phiên bản 1 từ giá trị mặc định.
        builder.Property(t => t.Version).HasDefaultValue(ProjectTask.InitialVersion).IsConcurrencyToken();

        builder.HasIndex(t => new { t.ProjectId, t.Status });
        builder.HasIndex(t => t.AssigneeId);
        builder.HasIndex(t => t.DueDate);

        builder.Ignore(t => t.DomainEvents);
    }
}
