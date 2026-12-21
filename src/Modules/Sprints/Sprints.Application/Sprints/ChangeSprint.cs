using Application.Abstractions.CQRS;
using Projects.Contracts;
using SharedKernel;
using Sprints.Application.Abstractions;
using Sprints.Domain.Entities;
using Sprints.Domain.Enums;

namespace Sprints.Application.Sprints;

public sealed record UpdateSprintCommand(Guid SprintId, Guid ActorId, string Name, string? Goal, DateTime? StartDate, DateTime? EndDate)
    : ICommand<Result>;
public sealed record DeleteSprintCommand(Guid SprintId, Guid ActorId) : ICommand<Result>;

public sealed class ChangeSprintHandler(IProjectsModuleApi projects, ISprintRepository sprints, ISprintsUnitOfWork unitOfWork)
    : ICommandHandler<UpdateSprintCommand, Result>, ICommandHandler<DeleteSprintCommand, Result>
{
    public Task<Result> Handle(UpdateSprintCommand request, CancellationToken ct) =>
        ChangeAsync(request.SprintId, request.ActorId,
            sprint => sprint.Update(request.Name, request.Goal, request.StartDate, request.EndDate), ct);

    public Task<Result> Handle(DeleteSprintCommand request, CancellationToken ct) =>
        ChangeAsync(request.SprintId, request.ActorId, sprint =>
        {
            sprints.Remove(sprint);
            return Result.Success();
        }, ct);

    private async Task<Result> ChangeAsync(Guid sprintId, Guid actorId, Func<Sprint, Result> change, CancellationToken ct)
    {
        var sprint = await sprints.GetByIdAsync(sprintId, ct);
        if (sprint is null) return Result.NotFound("Không tìm thấy sprint.");
        var role = await projects.GetMemberRoleAsync(sprint.ProjectId, actorId, ct);
        if (!SprintAuthorization.IsOwnerOrAdmin(role))
            return Result.Forbidden("Chỉ Owner hoặc Admin được quản lý sprint.");
        if (!await projects.IsProjectActiveAsync(sprint.ProjectId, ct))
            return Result.Conflict("Dự án đã lưu trữ.");
        if (sprint.Status != SprintStatus.Planned)
            return Result.Conflict("Chỉ có thể sửa hoặc xóa sprint đang ở trạng thái Planned.");

        var result = change(sprint);
        if (result.IsFailure) return result;
        try
        {
            await unitOfWork.SaveChangesAsync(ct);
            return Result.Success();
        }
        catch (SprintConcurrencyException)
        {
            return Result.Conflict(SprintConcurrencyException.ConflictMessage);
        }
    }
}
