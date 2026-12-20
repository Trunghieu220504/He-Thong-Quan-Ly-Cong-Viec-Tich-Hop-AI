using Application.Abstractions.CQRS;
using Projects.Contracts;
using SharedKernel;
using Sprints.Contracts;
using Sprints.Application.Abstractions;

namespace Sprints.Application.Sprints.CompleteSprint;

public sealed class CompleteSprintCommandHandler(
    IProjectsModuleApi projects,
    ISprintRepository sprints,
    ISprintsUnitOfWork unitOfWork,
    ISprintProgressRecorder progress)
    : ICommandHandler<CompleteSprintCommand, Result>
{
    public async Task<Result> Handle(CompleteSprintCommand request, CancellationToken cancellationToken)
    {
        var sprint = await sprints.GetByIdAsync(request.SprintId, cancellationToken);
        if (sprint is null)
            return Result.NotFound("Không tìm thấy sprint.");

        var role = await projects.GetMemberRoleAsync(sprint.ProjectId, request.ActorId, cancellationToken);
        if (!SprintAuthorization.IsOwnerOrAdmin(role))
            return Result.Forbidden("Chỉ Owner hoặc Admin của dự án mới được hoàn tất sprint.");
        if (!await projects.IsProjectActiveAsync(sprint.ProjectId, cancellationToken))
            return Result.Conflict("Dự án đã lưu trữ.");

        var completed = sprint.Complete();
        if (completed.IsFailure)
            return completed;

        try
        {
            await progress.CaptureAsync(sprint, SprintProgressReason.SprintCompleted, taskId: null, cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            return Result.Success();
        }
        catch (SprintConcurrencyException)
        {
            return Result.Conflict(SprintConcurrencyException.ConflictMessage);
        }
    }
}
