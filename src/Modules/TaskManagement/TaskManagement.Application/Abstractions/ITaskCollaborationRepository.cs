using TaskManagement.Domain.Entities;

namespace TaskManagement.Application.Abstractions;

public interface ITaskCollaborationRepository
{
    Task<TaskComment?> GetCommentAsync(Guid commentId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TaskComment>> GetCommentsAsync(Guid taskId, int page, int pageSize, CancellationToken cancellationToken = default);
    Task<int> CountCommentsAsync(Guid taskId, CancellationToken cancellationToken = default);
    void Add(TaskComment comment);
    void Add(TaskAuditEntry entry);
    Task<IReadOnlyList<TaskAuditEntry>> GetAuditAsync(Guid taskId, int page, int pageSize, CancellationToken cancellationToken = default);
}
