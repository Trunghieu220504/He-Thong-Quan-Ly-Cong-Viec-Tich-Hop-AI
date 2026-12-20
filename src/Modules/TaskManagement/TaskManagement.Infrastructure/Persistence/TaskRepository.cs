using Microsoft.EntityFrameworkCore;
using TaskManagement.Application.Abstractions;
using TaskManagement.Domain.Entities;
using TaskManagement.Domain.Enums;

namespace TaskManagement.Infrastructure.Persistence;

internal sealed class TaskRepository(TaskManagementDbContext db) : ITaskRepository
{
    public Task<ProjectTask?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.Tasks.FirstOrDefaultAsync(t => t.Id == id, cancellationToken);

    public Task<bool> HasChildrenAsync(Guid id, bool openOnly, CancellationToken cancellationToken) =>
        db.Tasks.AnyAsync(t => t.ParentTaskId == id && (!openOnly || t.Status != ProjectTaskStatus.Done), cancellationToken);

    public Task<Guid[]> GetAssignedUserIdsAsync(Guid projectId, CancellationToken cancellationToken) =>
        db.Tasks.Where(t => t.ProjectId == projectId && t.AssigneeId.HasValue)
            .Select(t => t.AssigneeId!.Value).Distinct().ToArrayAsync(cancellationToken);

    public async Task<(IReadOnlyList<ProjectTask> Items, int TotalCount)> GetPageByProjectAsync(
        Guid projectId, ProjectTaskStatus? status, TaskPriority? priority, Guid? assigneeId,
        string? search, DateTime? dueFrom, DateTime? dueTo, string? label,
        int page, int pageSize, CancellationToken cancellationToken = default, Guid[]? searchAssignees = null)
    {
        var query = db.Tasks.AsNoTracking().Where(t => t.ProjectId == projectId);
        if (status is { } s)
            query = query.Where(t => t.Status == s);
        if (priority is { } p)
            query = query.Where(t => t.Priority == p);
        if (assigneeId is { } id)
            query = query.Where(t => t.AssigneeId == id);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            var matchedIds = searchAssignees ?? [];
            query = query.Where(t => (t.AssigneeId.HasValue && matchedIds.Contains(t.AssigneeId.Value)) ||
                t.Id.ToString().Contains(term) || t.Title.ToLower().Contains(term) || (t.Description != null && t.Description.ToLower().Contains(term)));
        }
        if (dueFrom is { } from)
            query = query.Where(t => t.DueDate >= from);
        if (dueTo is { } to)
            query = query.Where(t => t.DueDate <= to);
        if (!string.IsNullOrWhiteSpace(label))
        {
            var normalizedLabel = label.Trim().ToLowerInvariant();
            query = query.Where(t => t.LabelsCsv.Contains("," + normalizedLabel + ","));
        }

        var total = await query.CountAsync(cancellationToken);
        var offset = (page - 1L) * pageSize;
        if (offset >= total)
            return ([], total);

        var items = await query
            .OrderBy(t => t.CreatedAt)
            .ThenBy(t => t.Id)
            .Skip((int)offset)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        return (items, total);
    }

    public void Add(ProjectTask task) => db.Tasks.Add(task);
}
