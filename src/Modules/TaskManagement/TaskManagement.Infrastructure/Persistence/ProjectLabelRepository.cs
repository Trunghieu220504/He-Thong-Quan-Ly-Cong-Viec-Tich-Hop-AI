using Microsoft.EntityFrameworkCore;
using TaskManagement.Application.Abstractions;
using TaskManagement.Domain.Entities;

namespace TaskManagement.Infrastructure.Persistence;

internal sealed class ProjectLabelRepository(TaskManagementDbContext db) : IProjectLabelRepository
{
    public async Task<IReadOnlyList<ProjectLabel>> ListAsync(Guid projectId, CancellationToken ct) =>
        await db.ProjectLabels.AsNoTracking().Where(label => label.ProjectId == projectId)
            .OrderBy(label => label.Name).ToListAsync(ct);

    public Task<ProjectLabel?> FindAsync(Guid projectId, Guid labelId, CancellationToken ct) =>
        db.ProjectLabels.SingleOrDefaultAsync(label => label.ProjectId == projectId && label.Id == labelId, ct);

    public Task<bool> ExistsAsync(Guid projectId, string name, CancellationToken ct) =>
        db.ProjectLabels.AnyAsync(label => label.ProjectId == projectId && label.Name == name, ct);

    public async Task<IReadOnlyList<ProjectTask>> FindTasksAsync(Guid projectId, string name, CancellationToken ct)
    {
        var token = $",{name},";
        return await db.Tasks.Where(task => task.ProjectId == projectId && task.LabelsCsv.Contains(token))
            .ToListAsync(ct);
    }

    public void Add(ProjectLabel label) => db.ProjectLabels.Add(label);
    public void Remove(ProjectLabel label) => db.ProjectLabels.Remove(label);
}
