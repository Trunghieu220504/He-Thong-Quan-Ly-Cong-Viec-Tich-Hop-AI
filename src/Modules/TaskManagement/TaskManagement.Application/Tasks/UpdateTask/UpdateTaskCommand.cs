using Application.Abstractions.CQRS;
using SharedKernel;
using TaskManagement.Domain.Entities;

namespace TaskManagement.Application.Tasks.UpdateTask;
public sealed record UpdateTaskCommand(Guid TaskId, Guid ActorId, string Title, string? Description,
    string Priority, DateTime? DueDate, double? EstimatedHours, int ProgressPercent,
    int? ExpectedVersion = null, IReadOnlyCollection<string>? Labels = null, IReadOnlyList<TaskChecklistItem>? Subtasks = null)
    : ICommand<Result<TaskDto>>;
