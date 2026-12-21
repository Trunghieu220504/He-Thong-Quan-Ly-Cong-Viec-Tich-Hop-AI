namespace TaskManagement.Contracts;

public interface ITaskHistoryApi
{
    Task<IReadOnlyList<TaskHistorySnapshot>> ReadProjectHistoryAsync(
        Guid projectId, DateTime fromUtc, DateTime untilUtc, int offset, int limit,
        CancellationToken cancellationToken = default);
}

public sealed record TaskHistorySnapshot(
    Guid TaskId, Guid ProjectId, int Version, DateTime RecordedAtUtc,
    ProjectTaskStatus Status, Guid? AssigneeId, DateTime? DueDate,
    double? EstimatedHours, int ProgressPercent, bool IsDeleted, string? Title = null, Guid? ParentTaskId = null);
