using Microsoft.EntityFrameworkCore;
using Projects.Application.Abstractions;
using Projects.Domain.Entities;

namespace Projects.Infrastructure.Persistence;

internal sealed class ProjectRepository(ProjectsDbContext db) : IProjectRepository
{
    public Task<Project?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default, bool includeMilestones = false)
    {
        IQueryable<Project> query = db.Projects.Include(p => p.Members);
        if (includeMilestones) query = query.Include(p => p.Milestones).AsSplitQuery();
        return query.FirstOrDefaultAsync(p => p.Id == id, cancellationToken);
    }

    public async Task<(IReadOnlyList<Project> Items, int TotalCount)> GetPageByMemberAsync(
        Guid userId, int page, int pageSize, CancellationToken cancellationToken = default, string? search = null)
    {
        var query = db.Projects.AsNoTracking()
            .Where(p => p.Members.Any(m => m.UserId == userId));

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            query = query.Where(p => p.Name.ToLower().Contains(term)
                || (p.Description != null && p.Description.ToLower().Contains(term)));
        }

        var total = await query.CountAsync(cancellationToken);
        var offset = ((long)page - 1) * pageSize;
        if (offset >= total) return ([], total);

        var items = await query
            .Include(p => p.Members)
            .OrderByDescending(p => p.CreatedAt)
            .ThenBy(p => p.Id)
            .Skip((int)offset)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        return (items, total);
    }

    public void Add(Project project) => db.Projects.Add(project);
}
