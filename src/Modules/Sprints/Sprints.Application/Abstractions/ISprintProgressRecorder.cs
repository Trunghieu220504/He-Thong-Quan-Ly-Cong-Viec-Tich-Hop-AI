using Sprints.Contracts;
using Sprints.Domain.Entities;

namespace Sprints.Application.Abstractions;

public interface ISprintProgressRecorder
{
    Task CaptureAsync(Sprint sprint, SprintProgressReason reason, Guid? taskId, CancellationToken ct);
}
