using TaskManagement.Domain.Entities;

namespace TaskManagement.Application.Abstractions;

public interface ITaskManagementUnitOfWork
{
    void AddAuditEntry(TaskAuditEntry entry);
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
