using EventBus;
using Notifications.Application.Abstractions;
using Notifications.Domain.Entities;
using Projects.Contracts;
using RiskAI.Contracts;
using TaskManagement.Contracts;

namespace Notifications.Application.EventHandlers;

public sealed class HighRiskNotificationPolicy(
    ITaskModuleApi tasks, IProjectsModuleApi projects, IRiskAlertState risk, TimeProvider clock)
{
    public async Task<TaskSummary?> ReadCurrentTaskAsync(
        Guid projectId, Guid taskId, int version, DateTimeOffset asOf, CancellationToken ct)
    {
        if (asOf > clock.GetUtcNow() || !await projects.IsProjectActiveAsync(projectId, ct))
            return null;
        var task = await tasks.GetTaskAsync(taskId, ct);
        if (task is null || task.ProjectId != projectId || task.Version != version
            || task.Status == ProjectTaskStatus.Done || task.DueDate is not { } due
            || DateTime.SpecifyKind(due, DateTimeKind.Utc) <= clock.GetUtcNow().UtcDateTime
            || !await risk.IsCurrentHighAlertAsync(projectId, taskId, version, asOf, ct))
            return null;
        return task;
    }

    public async Task<bool> MayDeliverAsync(Notification notice, string role, CancellationToken ct)
    {
        if (notice.Type != NotificationTypes.TaskHighRisk) return true;
        if (notice.RiskTaskVersion is not { } version || notice.RiskAlertedAtUtc is not { } asOf)
            return false;
        var task = await ReadCurrentTaskAsync(notice.ProjectId, notice.TaskId, version, asOf, ct);
        return task is not null && (task.AssigneeId == notice.UserId || role is "Owner" or "Admin");
    }
}

public sealed class TaskHighRiskNotificationHandler(
    IProjectsModuleApi projects, INotificationRepository repository, HighRiskNotificationPolicy policy)
    : IIntegrationEventHandler<TaskHighRiskIntegrationEvent>
{
    public async Task Handle(TaskHighRiskIntegrationEvent alert, CancellationToken ct = default)
    {
        var task = await policy.ReadCurrentTaskAsync(alert.ProjectId, alert.TaskId, alert.TaskVersion, alert.AsOfUtc, ct);
        if (task is null || task.DueDate != alert.DueAtUtc.UtcDateTime || task.AssigneeId != alert.AssigneeId)
            return;

        var recipients = (await projects.GetProjectManagerIdsAsync(alert.ProjectId, ct)).ToHashSet();
        if (task.AssigneeId is { } assignee) recipients.Add(assignee);
        foreach (var recipient in recipients)
        {
            var role = await projects.GetMemberRoleAsync(alert.ProjectId, recipient, ct);
            if (role is null || (recipient != task.AssigneeId && role is not ("Owner" or "Admin"))) continue;

            var notification = Notification.Create(alert.EventId, recipient, NotificationTypes.TaskHighRisk,
                "Nguy cơ trễ hạn cao",
                $"AI đánh giá công việc \"{task.Title}\" có nguy cơ trễ hạn cao (hạn {alert.DueAtUtc:HH:mm dd/MM/yyyy} UTC). "
                + $"Dự đoán lúc {alert.AsOfUtc:HH:mm dd/MM/yyyy} UTC, mô hình {alert.ModelVersion}.",
                alert.TaskId, alert.ProjectId, alert.OccurredAtUtc, alert.TaskVersion, alert.AsOfUtc);
            await repository.TryAddIdempotentAsync(notification, ct);
        }
    }
}
