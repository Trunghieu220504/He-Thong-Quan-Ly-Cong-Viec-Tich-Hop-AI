using Infrastructure.Persistence;
using Infrastructure.Persistence.Outbox;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TaskManagement.Application.Abstractions;
using TaskManagement.Domain.Entities;

namespace TaskManagement.Infrastructure.Persistence;

public sealed class TaskManagementDbContext : BaseDbContext, ITaskManagementUnitOfWork
{
    public const string Schema = "tasks";

    public TaskManagementDbContext(DbContextOptions<TaskManagementDbContext> options) : base(options) { }

    public DbSet<ProjectTask> Tasks => Set<ProjectTask>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<TaskComment> Comments => Set<TaskComment>();
    public DbSet<TaskAuditEntry> AuditEntries => Set<TaskAuditEntry>();
    internal DbSet<ProjectLabel> ProjectLabels => Set<ProjectLabel>();
    internal DbSet<TaskDeadlineReminder> DeadlineReminders => Set<TaskDeadlineReminder>();
    internal DbSet<TaskHistoryRow> TaskHistory => Set<TaskHistoryRow>();

    internal const string DeadlineReminderKey = "PK_task_deadline_reminders";

    public void AddAuditEntry(TaskAuditEntry entry) => AuditEntries.Add(entry);

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        EnsureAuditEntriesAreAppendOnly();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        EnsureAuditEntriesAreAppendOnly();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void EnsureAuditEntriesAreAppendOnly()
    {
        if (ChangeTracker.Entries<TaskAuditEntry>().Any(entry =>
            entry.State is EntityState.Modified or EntityState.Deleted))
            throw new InvalidOperationException("Task audit entries are append-only.");
    }

    /// <summary>Đổi lỗi đồng thời của EF thành <see cref="TaskConcurrencyException"/> để Application không phụ thuộc EF.</summary>
    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        var capturedAt = DateTime.UtcNow;
        var snapshots = ChangeTracker.Entries<ProjectTask>()
            .Where(entry => entry.State == EntityState.Added ||
                (entry.State == EntityState.Modified && entry.Property(task => task.Version).IsModified))
            .Select(entry => TaskHistoryRow.Capture(entry.Entity, capturedAt))
            .ToArray();
        TaskHistory.AddRange(snapshots);
        try
        {
            return await base.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new TaskConcurrencyException(ex);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_project_labels_ProjectId_Name" })
        {
            throw new TaskConcurrencyException(ex);
        }
        finally
        {
            foreach (var snapshot in snapshots)
                Entry(snapshot).State = EntityState.Detached;
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(TaskManagementDbContext).Assembly);
        modelBuilder.ApplyConfiguration(new OutboxMessageConfiguration());
        modelBuilder.Entity<ProjectLabel>(label =>
        {
            label.ToTable("project_labels");
            label.HasKey(row => row.Id);
            label.Property(row => row.Id).ValueGeneratedNever();
            label.Property(row => row.Name).HasMaxLength(ProjectLabel.NameLimit);
            label.Property(row => row.Revision).IsConcurrencyToken();
            label.HasIndex(row => new { row.ProjectId, row.Name }).IsUnique();
        });
        modelBuilder.Entity<TaskHistoryRow>(history =>
        {
            history.ToTable("task_history");
            history.HasKey(row => row.Id);
            history.Property(row => row.Id).ValueGeneratedNever();
            history.HasIndex(row => new { row.ProjectId, row.RecordedAtUtc, row.TaskId, row.Version });
            history.Property(row => row.Status).HasConversion<string>().HasMaxLength(20);
            history.Property(row => row.Title).HasMaxLength(ProjectTask.TitleMaxLength);
        });
        modelBuilder.Entity<TaskDeadlineReminder>(reminder =>
        {
            reminder.ToTable("task_deadline_reminders");
            reminder.HasKey(r => new { r.TaskId, r.ReminderDate }).HasName(DeadlineReminderKey);
        });
    }
}
