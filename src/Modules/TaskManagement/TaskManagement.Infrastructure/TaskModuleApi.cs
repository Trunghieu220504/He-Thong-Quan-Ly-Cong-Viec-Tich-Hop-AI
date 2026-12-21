using Infrastructure.Persistence.Outbox;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Projects.Contracts;
using TaskManagement.Contracts;
using TaskManagement.Contracts.Events;
using TaskManagement.Domain.Entities;
using TaskManagement.Infrastructure.Persistence;
using DomainStatus = TaskManagement.Domain.Enums.ProjectTaskStatus;

namespace TaskManagement.Infrastructure;

internal sealed class TaskModuleApi(TaskManagementDbContext db, IProjectsModuleApi? projects = null)
    : ITaskModuleApi, ITaskRiskSnapshotApi, ITaskHistoryApi
{
    public async Task<ProjectTaskStats> GetProjectStatsAsync(
        Guid projectId, DateTime utcNow, CancellationToken cancellationToken = default)
    {
        var grouped = await db.Tasks.AsNoTracking()
            .Where(t => t.ProjectId == projectId)
            .GroupBy(t => t.AssigneeId)
            .Select(g => new
            {
                AssigneeId = g.Key,
                Total = g.Count(),
                Todo = g.Count(t => t.Status == DomainStatus.Todo),
                InProgress = g.Count(t => t.Status == DomainStatus.InProgress),
                Done = g.Count(t => t.Status == DomainStatus.Done),
                Overdue = g.Count(t => t.DueDate < utcNow && t.Status != DomainStatus.Done)
            })
            .OrderBy(g => g.AssigneeId)
            .ToListAsync(cancellationToken);

        return new ProjectTaskStats(
            grouped.Sum(g => g.Total), grouped.Sum(g => g.Todo),
            grouped.Sum(g => g.InProgress), grouped.Sum(g => g.Done), grouped.Sum(g => g.Overdue),
            grouped.Select(g => new AssigneeTaskCount(g.AssigneeId, g.Total, g.Done)).ToArray());
    }

    public async Task<TaskSummary?> GetTaskAsync(Guid taskId, CancellationToken cancellationToken = default)
    {
        var task = await db.Tasks.AsNoTracking().FirstOrDefaultAsync(t => t.Id == taskId, cancellationToken);
        return task is null ? null : ToSummary(task);
    }

    public async Task<IReadOnlyList<TaskSummary>> ReadCandidatesAsync(
        Guid? afterTaskId, DateTime utcNow, int limit, CancellationToken cancellationToken = default)
    {
        if (limit <= 0) return [];
        var query = db.Tasks.AsNoTracking().Where(task => task.Status != DomainStatus.Done && task.DueDate > utcNow);
        var candidates = new List<TaskSummary>();
        var activeProjects = new Dictionary<Guid, bool>();
        var batchSize = Math.Clamp(limit, 50, 500);
        while (candidates.Count < limit)
        {
            var batch = afterTaskId is { } after ? query.Where(task => task.Id.CompareTo(after) > 0) : query;
            var rows = await batch.OrderBy(task => task.Id).Take(batchSize).ToListAsync(cancellationToken);
            foreach (var row in rows)
            {
                if (!activeProjects.TryGetValue(row.ProjectId, out var active))
                {
                    active = projects is null || await projects.IsProjectActiveAsync(row.ProjectId, cancellationToken);
                    activeProjects.Add(row.ProjectId, active);
                }

                if (active)
                    candidates.Add(ToSummary(row));
                if (candidates.Count == limit)
                    return candidates;
            }

            if (rows.Count < batchSize)
                break;
            afterTaskId = rows[^1].Id;
        }

        return candidates;
    }

    public async Task<IReadOnlyList<TaskHistorySnapshot>> ReadProjectHistoryAsync(
        Guid projectId, DateTime fromUtc, DateTime untilUtc, int offset, int limit,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, 500);
        if (fromUtc.Kind != DateTimeKind.Utc || untilUtc.Kind != DateTimeKind.Utc || fromUtc >= untilUtc)
            throw new ArgumentException("History requires an increasing UTC time range.");

        var rows = await db.TaskHistory.AsNoTracking()
            .Where(row => row.ProjectId == projectId && row.RecordedAtUtc >= fromUtc && row.RecordedAtUtc < untilUtc)
            .OrderBy(row => row.RecordedAtUtc).ThenBy(row => row.TaskId).ThenBy(row => row.Version)
            .Skip(offset).Take(limit).ToListAsync(cancellationToken);
        return rows.ConvertAll(row => new TaskHistorySnapshot(
            row.TaskId, row.ProjectId, row.Version, DateTime.SpecifyKind(row.RecordedAtUtc, DateTimeKind.Utc),
            ToContract(row.Status),
            row.AssigneeId, row.DueDate is { } due ? DateTime.SpecifyKind(due, DateTimeKind.Utc) : null,
            row.EstimatedHours, row.ProgressPercent, row.IsDeleted, row.Title, row.ParentTaskId));
    }

    public async Task<TaskStatusCounts> CountByStatusAsync(
        IReadOnlyCollection<Guid> taskIds, CancellationToken cancellationToken = default)
    {
        if (taskIds.Count == 0) return new TaskStatusCounts(0, 0, 0, 0);

        var ids = taskIds.Distinct().ToArray();
        var grouped = await db.Tasks.AsNoTracking()
            .Where(t => ids.Contains(t.Id))
            .GroupBy(t => t.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);

        int Count(DomainStatus status) => grouped.FirstOrDefault(g => g.Status == status)?.Count ?? 0;

        var todo = Count(DomainStatus.Todo);
        var inProgress = Count(DomainStatus.InProgress);
        var done = Count(DomainStatus.Done);
        return new TaskStatusCounts(todo + inProgress + done, todo, inProgress, done);
    }

    public async Task<IReadOnlyList<TaskSummary>> GetProjectTasksAsync(Guid projectId, CancellationToken cancellationToken = default)
    {
        var tasks = await db.Tasks.AsNoTracking().Where(t => t.ProjectId == projectId).OrderBy(t => t.Id).ToListAsync(cancellationToken);
        return tasks.ConvertAll(ToSummary);
    }

    public Task<bool> HasAssignedTasksAsync(Guid projectId, Guid assigneeId, CancellationToken cancellationToken = default) =>
        db.Tasks.AnyAsync(task => task.ProjectId == projectId && task.AssigneeId == assigneeId, cancellationToken);

    public async Task<int> QueueDueSoonRemindersAsync(DateTime utcNow, CancellationToken cancellationToken = default)
    {
        var through = utcNow.AddHours(24);
        var day = DateOnly.FromDateTime(utcNow);
        var candidates = await db.Tasks.AsNoTracking()
            .Where(t => t.AssigneeId != null && t.Status != DomainStatus.Done &&
                t.DueDate >= utcNow && t.DueDate <= through)
            .Where(t => !db.DeadlineReminders.Any(r => r.TaskId == t.Id && r.ReminderDate == day))
            .Select(t => new { t.Id, t.ProjectId, t.Title, t.AssigneeId, DueDate = t.DueDate!.Value })
            .ToListAsync(cancellationToken);

        var queued = 0;
        var activeProjects = new Dictionary<Guid, bool>();
        foreach (var task in candidates)
        {
            if (projects is not null)
            {
                if (!activeProjects.TryGetValue(task.ProjectId, out var active))
                {
                    active = await projects.IsProjectActiveAsync(task.ProjectId, cancellationToken);
                    activeProjects.Add(task.ProjectId, active);
                }
                if (!active || await projects.GetMemberRoleAsync(task.ProjectId, task.AssigneeId!.Value, cancellationToken) is null)
                    continue;
            }

            var reminder = new TaskDeadlineReminder(task.Id, day);
            var @event = new TaskDueSoonIntegrationEvent(
                Guid.NewGuid(), utcNow, task.Id, task.ProjectId, task.Title, task.AssigneeId,
                DateTime.SpecifyKind(task.DueDate, DateTimeKind.Utc));
            var message = OutboxMessage.Create(@event, utcNow);
            db.DeadlineReminders.Add(reminder);
            db.OutboxMessages.Add(message);

            try
            {
                // Commit the reminder key and its event together so retries cannot lose a reminder.
                await db.SaveChangesAsync(cancellationToken);
                queued++;
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException
            {
                SqlState: PostgresErrorCodes.UniqueViolation,
                ConstraintName: TaskManagementDbContext.DeadlineReminderKey
            })
            {
                // Another scanner has already queued this task for today.
            }
            finally
            {
                db.Entry(reminder).State = EntityState.Detached;
                db.Entry(message).State = EntityState.Detached;
            }
        }

        return queued;
    }

    private static TaskSummary ToSummary(ProjectTask task) =>
        new(task.Id, task.ProjectId, ToContract(task.Status), task.DueDate, task.AssigneeId,
            task.EstimatedHours, task.ProgressPercent, task.Version, task.Title, task.ParentTaskId);

    private static ProjectTaskStatus ToContract(DomainStatus status) => status switch
    {
        DomainStatus.Todo => ProjectTaskStatus.Todo,
        DomainStatus.InProgress => ProjectTaskStatus.InProgress,
        DomainStatus.Done => ProjectTaskStatus.Done,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Trạng thái công việc không được hỗ trợ.")
    };
}
