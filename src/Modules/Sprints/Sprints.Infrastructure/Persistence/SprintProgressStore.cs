using Microsoft.EntityFrameworkCore;
using Projects.Contracts;
using Sprints.Application.Abstractions;
using Sprints.Contracts;
using Sprints.Domain.Entities;
using Sprints.Domain.Enums;
using TaskManagement.Contracts;

namespace Sprints.Infrastructure.Persistence;

internal sealed class SprintProgressStore(SprintsDbContext db, ITaskModuleApi tasks, IProjectsModuleApi projects,
    TimeProvider clock)
    : ISprintProgressRecorder, ISprintProgressReadApi
{
    public Task CaptureAsync(Sprint sprint, SprintProgressReason reason, Guid? taskId, CancellationToken ct) =>
        AddSampleAsync(sprint, reason, taskId, eventId: null, ct);

    public async Task CaptureActiveSprintsAsync(CancellationToken ct)
    {
        var active = await db.Sprints.AsNoTracking().Include(s => s.Tasks)
            .Where(s => s.Status == SprintStatus.Active).ToListAsync(ct);
        foreach (var sprint in active)
        {
            if (await projects.IsProjectActiveAsync(sprint.ProjectId, ct))
                await AddSampleAsync(sprint, SprintProgressReason.Observed, taskId: null, eventId: null, ct);
        }
        await db.SaveChangesAsync(ct);
    }

    public async Task CaptureTaskChangeAsync(Guid taskId, Guid eventId, SprintProgressReason reason, CancellationToken ct)
    {
        var affected = await db.Sprints.AsNoTracking().Include(s => s.Tasks)
            .Where(s => s.Status != SprintStatus.Completed && s.Tasks.Any(link => link.TaskId == taskId))
            .Where(s => !db.Progress.Any(delta => delta.SprintId == s.Id && delta.EventId == eventId))
            .ToListAsync(ct);
        foreach (var sprint in affected)
        {
            if (await projects.IsProjectActiveAsync(sprint.ProjectId, ct))
                await AddSampleAsync(sprint, reason, taskId, eventId, ct);
        }
        await db.SaveChangesAsync(ct);
    }

    private async Task AddSampleAsync(Sprint sprint, SprintProgressReason reason, Guid? taskId, Guid? eventId, CancellationToken ct)
    {
        var ids = sprint.Tasks.Select(link => link.TaskId).ToArray();
        var counts = await tasks.CountByStatusAsync(ids, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        if (reason == SprintProgressReason.Observed)
        {
            var last = await db.Progress.AsNoTracking().Where(p => p.SprintId == sprint.Id)
                .OrderByDescending(p => p.ObservedAtUtc).FirstOrDefaultAsync(ct);
            if (last is not null && now - last.ObservedAtUtc < TimeSpan.FromMinutes(10)
                && last.Total == counts.Total && last.Completed == counts.Done)
                return;
        }
        db.Progress.Add(new SprintProgressSample(Guid.NewGuid(), sprint.Id, now, counts.Total, counts.Done, reason, taskId, eventId));
    }

    public async Task<SprintProgressReport> GetProgressAsync(Guid sprintId, TimeZoneInfo timeZone,
        DateTimeOffset asOf, CancellationToken ct = default)
    {
        var asOfUtc = asOf.UtcDateTime;
        var samples = await db.Progress.AsNoTracking().Where(p => p.SprintId == sprintId && p.ObservedAtUtc <= asOfUtc)
            .OrderBy(p => p.ObservedAtUtc).ThenBy(p => p.Id).ToListAsync(ct);
        var points = DailyPoints(samples, timeZone).ToArray();
        var scope = samples.Where(p => p.TaskId.HasValue && p.Reason is SprintProgressReason.TaskAdded
                or SprintProgressReason.TaskRemoved or SprintProgressReason.TaskDeleted)
            .Select(p => new SprintScopeChange(Utc(p.ObservedAtUtc), p.TaskId!.Value, p.Reason, p.Total)).ToArray();
        return new(sprintId, timeZone.Id, asOfUtc, points, scope);
    }

    public async Task<IReadOnlyList<ProjectSprintDailyPoint>> GetProjectDailyPointsAsync(Guid projectId, TimeZoneInfo timeZone,
        DateTime fromUtc, DateTime untilUtc, CancellationToken ct = default)
    {
        var rows = await (from sample in db.Progress.AsNoTracking()
            join sprint in db.Sprints.AsNoTracking().Where(sprint => sprint.ProjectId == projectId)
                on sample.SprintId equals sprint.Id
            where sample.ObservedAtUtc >= fromUtc && sample.ObservedAtUtc < untilUtc
            orderby sample.ObservedAtUtc, sample.Id
            select new { Sample = sample, sprint.Name }).ToListAsync(ct);

        return rows.GroupBy(row => (row.Sample.SprintId, row.Name))
            .SelectMany(group => DailyPoints(group.Select(row => row.Sample), timeZone)
                .Select(point => new ProjectSprintDailyPoint(group.Key.SprintId, group.Key.Name, point)))
            .OrderBy(row => row.Point.Date).ThenBy(row => row.SprintId).ToArray();
    }

    private static IEnumerable<SprintDailyPoint> DailyPoints(IEnumerable<SprintProgressSample> samples, TimeZoneInfo timeZone) =>
        samples.GroupBy(p => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(Utc(p.ObservedAtUtc), timeZone)))
            .Select(day =>
            {
                var last = day.Last();
                return new SprintDailyPoint(day.Key, Utc(last.ObservedAtUtc), last.Total, last.Completed, last.Total - last.Completed);
            });

    public async Task<SprintWorkloadReport?> GetWorkloadAsync(Guid sprintId, CancellationToken ct = default)
    {
        var sprint = await db.Sprints.AsNoTracking().Include(s => s.Tasks).SingleOrDefaultAsync(s => s.Id == sprintId, ct);
        if (sprint is null) return null;

        var sprintIds = sprint.Tasks.Select(link => link.TaskId).ToHashSet();
        if (sprintIds.Count == 0)
            return new SprintWorkloadReport(sprintId, clock.GetUtcNow().UtcDateTime, []);

        var projectTasks = await tasks.GetProjectTasksAsync(sprint.ProjectId, ct);
        var sprintTasks = projectTasks.Where(task => sprintIds.Contains(task.Id)).ToArray();
        var parentByTaskId = projectTasks.ToDictionary(task => task.Id, task => task.ParentTaskId);
        var visitedAncestors = new HashSet<Guid>();
        var withSprintDescendants = new HashSet<Guid>();
        foreach (var task in sprintTasks)
        {
            var parentId = task.ParentTaskId;
            while (parentId is { } id && visitedAncestors.Add(id) && parentByTaskId.TryGetValue(id, out parentId))
            {
                if (sprintIds.Contains(id))
                    withSprintDescendants.Add(id);
            }
        }

        var assignees = sprintTasks.GroupBy(task => task.AssigneeId)
            .Select(group =>
            {
                var open = group.Where(task => task.Status != ProjectTaskStatus.Done).ToArray();
                var estimable = open.Where(task => !withSprintDescendants.Contains(task.Id)).ToArray();
                var known = estimable.Where(task => task.EstimatedHours.HasValue).ToArray();
                return new SprintAssigneeWorkload(group.Key, group.Count(), open.Length,
                    estimable.Length > 0 && known.Length == 0 ? null : known.Sum(task =>
                        task.EstimatedHours!.Value * (1 - Math.Clamp(task.ProgressPercent, 0, 100) / 100d)),
                    estimable.Length - known.Length);
            }).OrderBy(row => row.AssigneeId).ToArray();
        return new(sprintId, clock.GetUtcNow().UtcDateTime, assignees);
    }

    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);
}
