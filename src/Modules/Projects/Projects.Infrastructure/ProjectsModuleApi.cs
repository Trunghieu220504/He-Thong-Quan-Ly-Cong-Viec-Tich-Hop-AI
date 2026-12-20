using Microsoft.EntityFrameworkCore;
using Projects.Contracts;
using Projects.Domain.Enums;
using Projects.Infrastructure.Persistence;

namespace Projects.Infrastructure;

/// <summary>
/// API cho module khác tra cứu quyền. Đây là đường nóng (mỗi request của Task/Sprints/Dashboard/RiskAI đều gọi),
/// nên chỉ đọc đúng cột cần dùng bằng một truy vấn nhẹ, không nạp và không theo dõi cả aggregate Project.
/// </summary>
internal sealed class ProjectsModuleApi(ProjectsDbContext db) : IProjectsModuleApi
{
    public async Task<string?> GetMemberRoleAsync(Guid projectId, Guid userId, CancellationToken ct = default)
    {
        var role = await db.ProjectMembers.AsNoTracking()
            .Where(m => m.ProjectId == projectId && m.UserId == userId)
            .Select(m => (ProjectRole?)m.Role)
            .FirstOrDefaultAsync(ct);

        return role?.ToString();
    }

    public Task<bool> ProjectExistsAsync(Guid projectId, CancellationToken ct = default) =>
        db.Projects.AsNoTracking().AnyAsync(p => p.Id == projectId, ct);

    public Task<bool> IsProjectActiveAsync(Guid projectId, CancellationToken ct = default) =>
        db.Projects.AsNoTracking().AnyAsync(p => p.Id == projectId && p.ArchivedAt == null, ct);

    public async Task<IReadOnlyList<Guid>> GetProjectManagerIdsAsync(Guid projectId, CancellationToken ct = default) =>
        await db.ProjectMembers.AsNoTracking()
            .Where(m => m.ProjectId == projectId && (m.Role == ProjectRole.Owner || m.Role == ProjectRole.Admin))
            .Select(m => m.UserId).ToListAsync(ct);
}
