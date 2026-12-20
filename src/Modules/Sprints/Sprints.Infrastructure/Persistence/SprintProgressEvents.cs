using EventBus;
using Sprints.Contracts;
using TaskManagement.Contracts.Events;

namespace Sprints.Infrastructure.Persistence;

internal sealed class SprintProgressEvents(SprintProgressStore progress)
    : IIntegrationEventHandler<TaskStatusChangedIntegrationEvent>, IIntegrationEventHandler<TaskDeletedIntegrationEvent>
{
    public Task Handle(TaskStatusChangedIntegrationEvent message, CancellationToken ct = default) =>
        progress.CaptureTaskChangeAsync(message.TaskId, message.EventId, SprintProgressReason.TaskStatusChanged, ct);

    public Task Handle(TaskDeletedIntegrationEvent message, CancellationToken ct = default) =>
        progress.CaptureTaskChangeAsync(message.TaskId, message.EventId, SprintProgressReason.TaskDeleted, ct);
}
