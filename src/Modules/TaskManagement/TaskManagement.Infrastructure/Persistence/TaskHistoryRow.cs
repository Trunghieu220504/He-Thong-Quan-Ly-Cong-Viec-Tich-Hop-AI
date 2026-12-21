using TaskManagement.Domain.Entities;
using TaskManagement.Domain.Enums;

namespace TaskManagement.Infrastructure.Persistence;

internal sealed record TaskHistoryRow(
    Guid Id, Guid TaskId, Guid ProjectId, int Version, DateTime RecordedAtUtc,
    ProjectTaskStatus Status, Guid? AssigneeId, DateTime? DueDate,
    double? EstimatedHours, int ProgressPercent, bool IsDeleted, string? Title, Guid? ParentTaskId)
{
    public static TaskHistoryRow Capture(ProjectTask task, DateTime recordedAtUtc) => new(
        Guid.NewGuid(), task.Id, task.ProjectId, task.Version, recordedAtUtc, task.Status, task.AssigneeId,
        task.DueDate, task.EstimatedHours, task.ProgressPercent, task.IsDeleted, task.Title, task.ParentTaskId);
}
