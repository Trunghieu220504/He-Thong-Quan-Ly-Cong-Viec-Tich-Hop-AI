using System.Text.Json;
using TaskManagement.Domain.Entities;

namespace TaskManagement.Application.Tasks.Collaboration;

internal sealed record TaskAuditChanges(
    int Version,
    string Priority,
    DateTime? DueDate,
    double? EstimatedHours,
    int ProgressPercent,
    int LabelCount,
    int ChecklistCount)
{
    public static TaskAuditChanges Capture(ProjectTask task) => new(
        task.Version, task.Priority.ToString(), task.DueDate, task.EstimatedHours,
        task.ProgressPercent, task.Labels.Count, task.Subtasks.Count);

    public string Serialize() => JsonSerializer.Serialize(this);

    public static TaskAuditEntry LabelsChanged(ProjectTask task, Guid actorId, IReadOnlyList<string> previousLabels) =>
        TaskAuditEntry.Create(task.Id, actorId, "task.labels.changed",
            string.Join(',', previousLabels), string.Join(',', task.Labels));
}
