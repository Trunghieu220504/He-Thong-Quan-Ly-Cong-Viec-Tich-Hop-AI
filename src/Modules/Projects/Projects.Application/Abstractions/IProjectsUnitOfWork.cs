namespace Projects.Application.Abstractions;

public interface IProjectsUnitOfWork
{
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}

public sealed class DuplicateMemberException(Exception inner)
    : Exception("Người dùng đã là thành viên của dự án này.", inner);

public sealed class ProjectConcurrencyException(Exception inner)
    : Exception("Dự án vừa thay đổi. Vui lòng tải lại và thử lại.", inner);
