using Application.Abstractions.CQRS;
using Projects.Contracts;
using SharedKernel;
using Sprints.Contracts;
using Sprints.Application.Abstractions;
using Sprints.Domain.Enums;
using TaskManagement.Contracts;

namespace Sprints.Application.Sprints.RemoveTaskFromSprint;

public sealed record RemoveTaskFromSprintCommand(Guid SprintId, Guid ActorId, Guid TaskId) : ICommand<Result>;

public sealed class RemoveTaskFromSprintCommandHandler(
    IProjectsModuleApi projects,
    ITaskModuleApi tasks,
    ISprintRepository sprints,
    ISprintsUnitOfWork unitOfWork, ISprintProgressRecorder progress) : ICommandHandler<RemoveTaskFromSprintCommand, Result>
{
    public async Task<Result> Handle(RemoveTaskFromSprintCommand request, CancellationToken cancellationToken)
    {
        var sprint = await sprints.GetByIdAsync(request.SprintId, cancellationToken);
        if (sprint is null)
            return Result.NotFound("Không tìm thấy sprint.");

        var role = await projects.GetMemberRoleAsync(sprint.ProjectId, request.ActorId, cancellationToken);
        if (!SprintAuthorization.IsOwnerOrAdmin(role))
            return Result.Forbidden("Chỉ Owner hoặc Admin của dự án mới được gỡ task khỏi sprint.");
        if (!await projects.IsProjectActiveAsync(sprint.ProjectId, cancellationToken))
            return Result.Conflict("Dự án đã lưu trữ.");

        if (sprint.Status == SprintStatus.Completed)
            return Result.Conflict("Không thể gỡ task khỏi sprint đã hoàn tất.");
        var task = await tasks.GetTaskAsync(request.TaskId, cancellationToken);
        if (task is null)
            return Result.NotFound("Không tìm thấy task.");
        if (task.ProjectId != sprint.ProjectId)
            return Result.ValidationFailure("Task phải thuộc cùng dự án với sprint.");

        var removed = sprint.RemoveTask(request.TaskId);
        if (removed.IsFailure)
            return removed;

        try
        {
            await progress.CaptureAsync(sprint, SprintProgressReason.TaskRemoved, request.TaskId, cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            return Result.Success();
        }
        catch (SprintConcurrencyException)
        {
            return Result.Conflict(SprintConcurrencyException.ConflictMessage);
        }
    }
}
