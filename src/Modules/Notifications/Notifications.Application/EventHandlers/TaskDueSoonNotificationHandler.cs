using EventBus;
using Notifications.Application.Abstractions;
using Notifications.Domain.Entities;
using Projects.Contracts;
using TaskManagement.Contracts;
using TaskManagement.Contracts.Events;

namespace Notifications.Application.EventHandlers;

public sealed class TaskDueSoonNotificationHandler(
    INotificationRepository repository,
    ITaskModuleApi tasks,
    TimeProvider clock,
    IProjectsModuleApi? projects = null) : IIntegrationEventHandler<TaskDueSoonIntegrationEvent>
{
    public async Task Handle(TaskDueSoonIntegrationEvent @event, CancellationToken ct = default)
    {
        if (@event.AssigneeId is not { } recipientId)
            return;
        if (projects is not null && (!await projects.IsProjectActiveAsync(@event.ProjectId, ct)
            || await projects.GetMemberRoleAsync(@event.ProjectId, recipientId, ct) is null))
            return;

        var current = await tasks.GetTaskAsync(@event.TaskId, ct);
        if (current is null || current.ProjectId != @event.ProjectId || current.AssigneeId != recipientId ||
            current.Status == ProjectTaskStatus.Done || current.DueDate != @event.DueDateUtc ||
            @event.DueDateUtc < clock.GetUtcNow().UtcDateTime)
            return;

        var notification = Notification.Create(
            @event.EventId,
            recipientId,
            NotificationTypes.TaskDueSoon,
            "Công việc sắp đến hạn",
            $"Công việc \"{current.Title ?? @event.TaskTitle}\" sẽ đến hạn lúc {@event.DueDateUtc:HH:mm dd/MM/yyyy} UTC.",
            @event.TaskId,
            @event.ProjectId,
            @event.OccurredAtUtc,
            taskDueDateUtc: @event.DueDateUtc);

        await repository.TryAddIdempotentAsync(notification, ct);
    }
}
