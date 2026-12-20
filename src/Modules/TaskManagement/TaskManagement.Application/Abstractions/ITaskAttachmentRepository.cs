using TaskManagement.Domain.Entities;

namespace TaskManagement.Application.Abstractions;

public interface ITaskAttachmentRepository
{
    void Add(TaskAttachment attachment);
    Task<TaskAttachment?> FindReadyAsync(Guid taskId, Guid id, CancellationToken ct);
    Task<IReadOnlyList<TaskAttachment>> ListReadyAsync(Guid taskId, int page, int pageSize, CancellationToken ct);
}
