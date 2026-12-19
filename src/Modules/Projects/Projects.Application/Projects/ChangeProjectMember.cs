using Application.Abstractions.CQRS;
using Projects.Application.Abstractions;
using Projects.Application.Projects.AddMember;
using SharedKernel;
using TaskManagement.Contracts;

namespace Projects.Application.Projects;

public sealed record ChangeMemberRoleCommand(Guid ProjectId, Guid ActorId, Guid UserId, string Role) : ICommand<Result>;
public sealed record RemoveMemberCommand(Guid ProjectId, Guid ActorId, Guid UserId) : ICommand<Result>;

public sealed class ChangeProjectMemberHandler(IProjectRepository projects, ITaskModuleApi tasks, IProjectsUnitOfWork unitOfWork)
    : ICommandHandler<ChangeMemberRoleCommand, Result>, ICommandHandler<RemoveMemberCommand, Result>
{
    public async Task<Result> Handle(ChangeMemberRoleCommand request, CancellationToken ct)
    {
        if (!AddMemberCommandValidator.TryParseAssignableRole(request.Role, out var role))
            return Result.ValidationFailure("Vai trò phải là Admin, Member hoặc Viewer.");
        var project = await projects.GetByIdAsync(request.ProjectId, ct);
        if (project is null) return Result.NotFound("Không tìm thấy dự án.");
        var member = project.Members.FirstOrDefault(m => m.UserId == request.UserId);
        if (!ProjectWriteAccess.CanManageMember(ProjectWriteAccess.RoleOf(project, request.ActorId), member?.Role, role))
            return Result.Forbidden("Bạn không có quyền đổi vai trò của thành viên này.");
        if (project.ArchivedAt.HasValue) return Result.Conflict("Dự án đã lưu trữ.");
        if (member is null) return Result.NotFound("Không tìm thấy thành viên.");

        project.ChangeMemberRole(member, role);
        return await ProjectWriteAccess.SaveAsync(unitOfWork, ct);
    }

    public async Task<Result> Handle(RemoveMemberCommand request, CancellationToken ct)
    {
        var project = await projects.GetByIdAsync(request.ProjectId, ct);
        if (project is null) return Result.NotFound("Không tìm thấy dự án.");
        var member = project.Members.FirstOrDefault(m => m.UserId == request.UserId);
        if (!ProjectWriteAccess.CanManageMember(ProjectWriteAccess.RoleOf(project, request.ActorId), member?.Role, null))
            return Result.Forbidden("Bạn không có quyền gỡ thành viên này.");
        if (project.ArchivedAt.HasValue) return Result.Conflict("Dự án đã lưu trữ.");
        if (member is null) return Result.NotFound("Không tìm thấy thành viên.");
        if (await tasks.HasAssignedTasksAsync(project.Id, request.UserId, ct))
            return Result.Conflict("Cần chuyển hoặc bỏ giao công việc trước khi gỡ thành viên.");

        project.RemoveMember(member);
        return await ProjectWriteAccess.SaveAsync(unitOfWork, ct);
    }
}
