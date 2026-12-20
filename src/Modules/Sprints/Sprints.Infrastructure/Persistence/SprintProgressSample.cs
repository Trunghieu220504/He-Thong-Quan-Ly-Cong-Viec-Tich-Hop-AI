using Sprints.Contracts;

namespace Sprints.Infrastructure.Persistence;

internal sealed record SprintProgressSample(Guid Id, Guid SprintId, DateTime ObservedAtUtc, int Total,
    int Completed, SprintProgressReason Reason, Guid? TaskId, Guid? EventId);
