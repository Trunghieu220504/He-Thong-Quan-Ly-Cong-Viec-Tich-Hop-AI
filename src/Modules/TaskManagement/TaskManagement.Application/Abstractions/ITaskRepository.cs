using TaskManagement.Domain.Entities;
using TaskManagement.Domain.Enums;

namespace TaskManagement.Application.Abstractions;

public interface ITaskRepository
{
    Task<ProjectTask?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<bool> HasChildrenAsync(Guid id, bool openOnly, CancellationToken cancellationToken);
    Task<Guid[]> GetAssignedUserIdsAsync(Guid projectId, CancellationToken cancellationToken);
    Task<(IReadOnlyList<ProjectTask> Items, int TotalCount)> GetPageByProjectAsync(
        Guid projectId, ProjectTaskStatus? status, TaskPriority? priority, Guid? assigneeId,
        string? search, DateTime? dueFrom, DateTime? dueTo, string? label,
        int page, int pageSize, CancellationToken cancellationToken = default, Guid[]? searchAssignees = null);
    void Add(ProjectTask task);
}
