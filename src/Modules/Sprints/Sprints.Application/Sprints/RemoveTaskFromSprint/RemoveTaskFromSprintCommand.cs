using Application.Abstractions.CQRS;
using Projects.Contracts;
using SharedKernel;
using Sprints.Application.Abstractions;

namespace Sprints.Application.Sprints.RemoveTaskFromSprint;

public sealed record RemoveTaskFromSprintCommand(Guid SprintId, Guid ActorId, Guid TaskId) : ICommand<Result>;

public sealed class RemoveTaskFromSprintCommandHandler(
    IProjectsModuleApi projects,
    ISprintRepository sprints,
    ISprintsUnitOfWork unitOfWork) : ICommandHandler<RemoveTaskFromSprintCommand, Result>
{
    public async Task<Result> Handle(RemoveTaskFromSprintCommand request, CancellationToken cancellationToken)
    {
        var sprint = await sprints.GetByIdAsync(request.SprintId, cancellationToken);
        if (sprint is null)
            return Result.NotFound("Không tìm thấy sprint.");

        var role = await projects.GetMemberRoleAsync(sprint.ProjectId, request.ActorId, cancellationToken);
        if (!SprintAuthorization.IsOwnerOrAdmin(role))
            return Result.Forbidden("Chỉ Owner hoặc Admin của dự án mới được gỡ task khỏi sprint.");

        // Existing sprint links can be removed even after the task has been soft-deleted.
        var removed = sprint.RemoveTask(request.TaskId);
        if (removed.IsFailure)
            return removed;

        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
            return Result.Success();
        }
        catch (SprintConcurrencyException)
        {
            return Result.Conflict(SprintConcurrencyException.ConflictMessage);
        }
    }
}
