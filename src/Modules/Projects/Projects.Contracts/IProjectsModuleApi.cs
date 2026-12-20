namespace Projects.Contracts;

public interface IProjectsModuleApi
{
    /// <summary>
    /// Vai trò của user trong dự án ("Owner" | "Admin" | "Member" | "Viewer"); null nếu không phải thành viên.
    /// </summary>
    Task<string?> GetMemberRoleAsync(Guid projectId, Guid userId, CancellationToken cancellationToken = default);

    Task<bool> ProjectExistsAsync(Guid projectId, CancellationToken cancellationToken = default);

    /// <summary>Archived projects retain their membership and history but cannot be changed or evaluated.</summary>
    Task<bool> IsProjectActiveAsync(Guid projectId, CancellationToken cancellationToken = default) =>
        ProjectExistsAsync(projectId, cancellationToken);

    Task<IReadOnlyList<Guid>> GetProjectManagerIdsAsync(Guid projectId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<Guid>>([]);
}
