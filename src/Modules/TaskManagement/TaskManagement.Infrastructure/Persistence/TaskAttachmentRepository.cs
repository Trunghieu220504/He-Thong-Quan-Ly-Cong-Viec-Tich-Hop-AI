using Microsoft.EntityFrameworkCore;
using TaskManagement.Application.Abstractions;
using TaskManagement.Domain.Entities;

namespace TaskManagement.Infrastructure.Persistence;

internal sealed class TaskAttachmentRepository(TaskManagementDbContext db) : ITaskAttachmentRepository
{
    public void Add(TaskAttachment attachment) => db.Set<TaskAttachment>().Add(attachment);

    public Task<TaskAttachment?> FindReadyAsync(Guid taskId, Guid id, CancellationToken ct) =>
        db.Set<TaskAttachment>().SingleOrDefaultAsync(row =>
            row.TaskId == taskId && row.Id == id && row.State == TaskAttachmentState.Ready, ct);

    public async Task<IReadOnlyList<TaskAttachment>> ListReadyAsync(Guid taskId, int page, int pageSize, CancellationToken ct) =>
        await db.Set<TaskAttachment>().AsNoTracking()
            .Where(row => row.TaskId == taskId && row.State == TaskAttachmentState.Ready)
            .OrderByDescending(row => row.CreatedAtUtc).ThenByDescending(row => row.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
}
