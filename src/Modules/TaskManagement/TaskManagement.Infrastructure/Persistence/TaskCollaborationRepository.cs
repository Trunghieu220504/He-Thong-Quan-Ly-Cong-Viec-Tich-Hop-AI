using Microsoft.EntityFrameworkCore;
using TaskManagement.Application.Abstractions;
using TaskManagement.Domain.Entities;

namespace TaskManagement.Infrastructure.Persistence;

internal sealed class TaskCollaborationRepository(TaskManagementDbContext db) : ITaskCollaborationRepository
{
    public Task<TaskComment?> GetCommentAsync(Guid commentId, CancellationToken cancellationToken = default) =>
        db.Comments.FirstOrDefaultAsync(x => x.Id == commentId, cancellationToken);

    public async Task<IReadOnlyList<TaskComment>> GetCommentsAsync(Guid taskId, int page, int pageSize, CancellationToken cancellationToken = default) =>
        await db.Comments.AsNoTracking()
            .Where(x => x.TaskId == taskId && !x.IsDeleted)
            .OrderBy(x => x.CreatedAtUtc)
            .ThenBy(x => x.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

    public Task<int> CountCommentsAsync(Guid taskId, CancellationToken cancellationToken = default) =>
        db.Comments.CountAsync(x => x.TaskId == taskId && !x.IsDeleted, cancellationToken);

    public void Add(TaskComment comment) => db.Comments.Add(comment);
    public void Add(TaskAuditEntry entry) => db.AuditEntries.Add(entry);

    public async Task<IReadOnlyList<TaskAuditEntry>> GetAuditAsync(Guid taskId, int page, int pageSize, CancellationToken cancellationToken = default) =>
        await db.AuditEntries.AsNoTracking()
            .Where(x => x.TaskId == taskId)
            .OrderByDescending(x => x.CreatedAtUtc)
            .ThenByDescending(x => x.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);
}
