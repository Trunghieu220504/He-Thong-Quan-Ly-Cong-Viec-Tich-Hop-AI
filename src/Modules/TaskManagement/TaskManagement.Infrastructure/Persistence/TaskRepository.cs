using Microsoft.EntityFrameworkCore;
using TaskManagement.Application.Abstractions;
using TaskManagement.Domain.Entities;
using TaskManagement.Domain.Enums;

namespace TaskManagement.Infrastructure.Persistence;

internal sealed class TaskRepository(TaskManagementDbContext db) : ITaskRepository
{
    public Task<ProjectTask?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.Tasks.FirstOrDefaultAsync(t => t.Id == id, cancellationToken);

    public async Task<(IReadOnlyList<ProjectTask> Items, int TotalCount)> GetPageByProjectAsync(
        Guid projectId, ProjectTaskStatus? status, TaskPriority? priority, Guid? assigneeId,
        string? search, DateTime? dueFrom, DateTime? dueTo, string? label,
        int page, int pageSize, CancellationToken cancellationToken = default)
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
            var term = search.Trim();
            query = query.Where(t => t.Title.Contains(term) || (t.Description != null && t.Description.Contains(term)));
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

        var items = await query
            .OrderBy(t => t.CreatedAt)
            .ThenBy(t => t.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        return (items, total);
    }

    public void Add(ProjectTask task) => db.Tasks.Add(task);
}
