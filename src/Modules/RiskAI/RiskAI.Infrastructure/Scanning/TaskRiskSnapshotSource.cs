using RiskAI.Application.Scanning;
using TaskManagement.Contracts;

namespace RiskAI.Infrastructure.Scanning;

internal sealed class TaskRiskSnapshotSource(
    ITaskRiskSnapshotApi snapshots, ITaskModuleApi tasks, TimeProvider clock) : IRiskScanTasks
{
    public async Task<RiskScanPage> ReadPageAsync(string? cursor, int limit, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var rows = await snapshots.ReadCandidatesAsync(
            cursor is null ? null : Guid.ParseExact(cursor, "D"), now.UtcDateTime, limit + 1, cancellationToken);
        var page = rows.Take(limit).Select(row => ToSnapshot(row, now)).ToArray();
        return new RiskScanPage(page, rows.Count > limit ? page[^1].TaskId.ToString("D") : null);
    }

    public async Task<RiskScanTask?> GetCurrentAsync(Guid taskId, CancellationToken cancellationToken)
    {
        var row = await tasks.GetTaskAsync(taskId, cancellationToken);
        return row is null ? null : ToSnapshot(row, clock.GetUtcNow());
    }

    private static RiskScanTask ToSnapshot(TaskSummary row, DateTimeOffset now)
    {
        DateTimeOffset? due = row.DueDate is { } date
            ? new DateTimeOffset(DateTime.SpecifyKind(date, DateTimeKind.Utc))
            : null;
        return new RiskScanTask(row.Id, row.ProjectId, row.Version, due, row.AssigneeId, row.EstimatedHours,
            row.ProgressPercent, row.Status != ProjectTaskStatus.Done && due > now);
    }
}
