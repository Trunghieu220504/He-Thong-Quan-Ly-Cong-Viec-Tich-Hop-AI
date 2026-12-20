using EventBus;
using Notifications.Application.Abstractions;
using Notifications.Domain.Entities;
using Projects.Contracts;
using TaskManagement.Contracts.Events;

namespace Notifications.Application.EventHandlers;

public sealed class TaskDueSoonNotificationHandler(
    INotificationRepository repository,
    IProjectsModuleApi? projects = null) : IIntegrationEventHandler<TaskDueSoonIntegrationEvent>
{
    public async Task Handle(TaskDueSoonIntegrationEvent @event, CancellationToken ct = default)
    {
        if (@event.AssigneeId is not { } recipientId)
            return;
        if (projects is not null && (!await projects.IsProjectActiveAsync(@event.ProjectId, ct)
            || await projects.GetMemberRoleAsync(@event.ProjectId, recipientId, ct) is null))
            return;

        var notification = Notification.Create(
            @event.EventId,
            recipientId,
            NotificationTypes.TaskDueSoon,
            "Công việc sắp đến hạn",
            $"Công việc \"{@event.TaskTitle}\" sẽ đến hạn lúc {@event.DueDateUtc:HH:mm dd/MM/yyyy} UTC.",
            @event.TaskId,
            @event.ProjectId,
            @event.OccurredAtUtc);

        await repository.TryAddIdempotentAsync(notification, ct);
    }
}
