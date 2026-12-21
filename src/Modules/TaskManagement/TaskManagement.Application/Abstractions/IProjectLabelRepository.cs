using TaskManagement.Domain.Entities;

namespace TaskManagement.Application.Abstractions;

public interface IProjectLabelRepository
{
    Task<IReadOnlyList<ProjectLabel>> ListAsync(Guid projectId, CancellationToken ct);
    Task<ProjectLabel?> FindAsync(Guid projectId, Guid labelId, CancellationToken ct);
    Task<bool> ExistsAsync(Guid projectId, string name, CancellationToken ct);
    Task<IReadOnlyList<ProjectTask>> FindTasksAsync(Guid projectId, string name, CancellationToken ct);
    void Add(ProjectLabel label);
    void Remove(ProjectLabel label);
}
