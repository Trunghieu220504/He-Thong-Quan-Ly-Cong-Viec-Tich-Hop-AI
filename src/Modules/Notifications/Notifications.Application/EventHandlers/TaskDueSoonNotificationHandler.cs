using EventBus;
using Notifications.Application.Abstractions;
using Notifications.Contracts;
using Notifications.Domain.Entities;
using Projects.Contracts;
using TaskManagement.Contracts.Events;

namespace Notifications.Application.EventHandlers;

public sealed class TaskDueSoonNotificationHandler(
    INotificationRepository repository,
    INotificationRealtimePusher realtimePusher,
    INotificationEmailSender emailSender,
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

        if (!await repository.TryAddIdempotentAsync(notification, ct))
            return;

        var dto = new NotificationDto(
            notification.Id, notification.Type, notification.Title, notification.Message,
            notification.TaskId, notification.ProjectId, notification.IsRead, notification.CreatedAt);

        try
        {
            await realtimePusher.PushToUserAsync(recipientId, dto, ct);
        }
        finally
        {
            if (!ct.IsCancellationRequested)
                await emailSender.SendTaskDueSoonEmailAsync(recipientId, @event.TaskTitle, @event.DueDateUtc, ct);
        }
    }
}
