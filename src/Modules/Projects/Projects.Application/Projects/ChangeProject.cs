using Application.Abstractions.CQRS;
using Projects.Application.Abstractions;
using Projects.Domain.Enums;
using SharedKernel;

namespace Projects.Application.Projects;

public sealed record UpdateProjectCommand(
    Guid ProjectId, Guid ActorId, string Name, string? Description, DateTime? StartDate, DateTime? EndDate)
    : ICommand<Result>;

public sealed record ArchiveProjectCommand(Guid ProjectId, Guid ActorId) : ICommand<Result>;

public sealed class ChangeProjectHandler(IProjectRepository projects, IProjectsUnitOfWork unitOfWork)
    : ICommandHandler<UpdateProjectCommand, Result>, ICommandHandler<ArchiveProjectCommand, Result>
{
    public async Task<Result> Handle(UpdateProjectCommand request, CancellationToken ct)
    {
        var project = await projects.GetByIdAsync(request.ProjectId, ct);
        if (project is null) return Result.NotFound("Không tìm thấy dự án.");
        if (!ProjectWriteAccess.IsManager(ProjectWriteAccess.RoleOf(project, request.ActorId)))
            return Result.Forbidden("Chỉ Owner hoặc Admin được sửa dự án.");

        var changed = project.Update(request.Name, request.Description, request.StartDate, request.EndDate);
        return changed.IsFailure ? changed : await ProjectWriteAccess.SaveAsync(unitOfWork, ct);
    }

    public async Task<Result> Handle(ArchiveProjectCommand request, CancellationToken ct)
    {
        var project = await projects.GetByIdAsync(request.ProjectId, ct);
        if (project is null) return Result.NotFound("Không tìm thấy dự án.");
        if (ProjectWriteAccess.RoleOf(project, request.ActorId) != ProjectRole.Owner)
            return Result.Forbidden("Chỉ Owner được lưu trữ dự án.");

        project.Archive();
        return await ProjectWriteAccess.SaveAsync(unitOfWork, ct);
    }
}
