using Identity.Contracts;
using RiskAI.Contracts;
using SharedKernel;
using Sprints.Contracts;
using TaskManagement.Contracts;

namespace Dashboard.Application.Reports;

internal sealed class ModuleWeeklyReportSource(ITaskHistoryApi history, ITaskModuleApi tasks,
    ISprintProgressReadApi sprints, IRiskReportReadApi risk, IIdentityModuleApi identity) : IWeeklyReportSource
{
    private const int HistoryPageSize = 100;

    public async Task<Result<WeeklyReportSnapshot>> ReadAsync(Guid projectId, WeeklyReportPeriod period, CancellationToken ct)
    {
        // The contract uses an exclusive upper limit; PostgreSQL timestamps have microsecond precision.
        var at = period.AsOfUtc;
        var until = at < period.ToUtcExclusive
            ? at.AddTicks(TimeSpan.TicksPerMicrosecond - at.Ticks % TimeSpan.TicksPerMicrosecond)
            : period.ToUtcExclusive;
        var snapshotAt = at < period.ToUtcExclusive ? at : period.ToUtcExclusive.AddTicks(-1);
        var latest = new Dictionary<Guid, TaskHistorySnapshot>();
        DateTimeOffset? firstObservation = null;
        for (var offset = 0; until.UtcDateTime > DateTime.UnixEpoch; offset += HistoryPageSize)
        {
            var page = await history.ReadProjectHistoryAsync(projectId, DateTime.UnixEpoch, until.UtcDateTime,
                offset, HistoryPageSize, ct);
            foreach (var row in page)
            {
                if (row.RecordedAtUtc > snapshotAt.UtcDateTime) continue;
                firstObservation ??= row.RecordedAtUtc;
                latest[row.TaskId] = row;
            }
            if (page.Count < HistoryPageSize) break;
        }

        // Carry unfinished work forward and include completed work observed within the selected window.
        var included = latest.Values.Where(row => !row.IsDeleted &&
                (row.Status != ProjectTaskStatus.Done || row.RecordedAtUtc >= period.FromUtc.UtcDateTime))
            .OrderBy(row => row.TaskId).ToArray();

        // Old snapshots omitted title and hierarchy. Current metadata is valid only for the exact same version.
        if (included.Any(row => row.Title is null))
        {
            var current = (await tasks.GetProjectTasksAsync(projectId, ct)).ToDictionary(task => task.Id);
            for (var index = 0; index < included.Length; index++)
            {
                var row = included[index];
                if (row.Title is null && current.TryGetValue(row.TaskId, out var task) && task.Version == row.Version)
                    included[index] = row with { Title = task.Title, ParentTaskId = task.ParentTaskId };
            }
        }

        var assigneeIds = included.Select(row => row.AssigneeId).OfType<Guid>().Distinct().ToArray();
        var users = assigneeIds.Length == 0 ? null : await identity.GetUserSummariesAsync(assigneeIds, ct);
        string? AssigneeName(Guid? id) => id is { } userId ? users?.GetValueOrDefault(userId)?.DisplayName : null;

        var recorded = included.Length == 0 ? [] : await risk.ReadRecordedProjectRisksAsync(projectId, ct);
        var riskByTask = recorded.Where(row => row.AssessedAtUtc <= snapshotAt).ToDictionary(row => row.TaskId);
        var rows = included.Select(row => new WeeklyReportTaskRow(row.TaskId, row.ParentTaskId, row.Title,
            AssigneeName(row.AssigneeId), row.Status.ToString(), row.DueDate, row.EstimatedHours, row.ProgressPercent,
            riskByTask.TryGetValue(row.TaskId, out var assessment) && assessment.TaskVersion == row.Version ? assessment.Level : null)).ToArray();

        var hasHierarchy = included.All(row => row.Title is not null);
        var unrated = rows.Count(row => row.Risk is null);
        int? CountRisk(string level) => unrated == rows.Length && rows.Length > 0 ? null : rows.Count(row => row.Risk == level);
        var totals = firstObservation is null ? null : new WeeklyReportTotals(
            hasHierarchy ? included.Count(row => row.ParentTaskId is null) : null,
            hasHierarchy ? included.Count(row => row.ParentTaskId is not null) : null,
            included.Count(row => row.Status == ProjectTaskStatus.Done),
            included.Count(row => row.Status != ProjectTaskStatus.Done && row.DueDate < snapshotAt.UtcDateTime),
            CountRisk("low"), CountRisk("medium"), CountRisk("high"), unrated);

        var parents = latest.Values.Where(row => !row.IsDeleted).Select(row => row.ParentTaskId).OfType<Guid>().ToHashSet();
        var workload = firstObservation is null ? null : included.GroupBy(row => row.AssigneeId).OrderBy(group => group.Key)
            .Select(group =>
            {
                var work = group.Where(row => row.Status != ProjectTaskStatus.Done && !parents.Contains(row.TaskId)).ToArray();
                var missing = work.Count(row => row.EstimatedHours is null);
                double? hours = !hasHierarchy || work.Length > 0 && missing == work.Length ? null : work.Sum(row =>
                    (row.EstimatedHours ?? 0) * (1 - Math.Clamp(row.ProgressPercent, 0, 100) / 100d));
                return new WeeklyReportWorkload(group.Key, AssigneeName(group.Key), group.Count(), hours, hasHierarchy ? missing : null);
            }).ToArray();

        var points = period.FromUtc < until ? await sprints.GetProjectDailyPointsAsync(projectId, period.TimeZone,
            period.FromUtc.UtcDateTime, until.UtcDateTime, ct) : [];
        var burndown = points.Where(row => row.Point.ObservedAtUtc <= snapshotAt.UtcDateTime)
            .Select(row => new WeeklyReportBurndownDay(row.Point.Date, row.Point.Total, row.Point.Completed,
                row.Point.Remaining, row.SprintId, row.SprintName)).ToArray();

        return Result<WeeklyReportSnapshot>.Success(new(rows, totals, workload, burndown.Length == 0 ? null : burndown,
            firstObservation, snapshotAt));
    }
}
