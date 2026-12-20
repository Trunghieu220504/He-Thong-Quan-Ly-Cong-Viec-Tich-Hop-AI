using Infrastructure.Persistence;
using Infrastructure.Persistence.Outbox;
using Microsoft.EntityFrameworkCore;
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
    internal DbSet<TaskDeadlineReminder> DeadlineReminders => Set<TaskDeadlineReminder>();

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
        try
        {
            return await base.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new TaskConcurrencyException(ex);
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(TaskManagementDbContext).Assembly);
        modelBuilder.ApplyConfiguration(new OutboxMessageConfiguration());
        modelBuilder.Entity<TaskDeadlineReminder>(reminder =>
        {
            reminder.ToTable("task_deadline_reminders");
            reminder.HasKey(r => new { r.TaskId, r.ReminderDate }).HasName(DeadlineReminderKey);
        });
    }
}
