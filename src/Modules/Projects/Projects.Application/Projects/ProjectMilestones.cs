using Application.Abstractions.CQRS;
using Projects.Application.Abstractions;
using Projects.Domain.Entities;
using SharedKernel;
using TaskManagement.Contracts;

namespace Projects.Application.Projects;

public sealed record MilestoneDto(Guid Id, string Name, DateTime DueDate, MilestoneStatus Status, IReadOnlyList<Guid> TaskIds)
{
    internal static MilestoneDto From(ProjectMilestone milestone) =>
        new(milestone.Id, milestone.Name, milestone.DueDate, milestone.Status, milestone.TaskIds);
}

public sealed record GetMilestonesQuery(Guid ProjectId, Guid ActorId) : IQuery<Result<IReadOnlyList<MilestoneDto>>>;

public sealed record SaveMilestoneCommand(
    Guid ProjectId, Guid ActorId, Guid? MilestoneId, string Name, DateTime? DueDate, MilestoneStatus? Status, Guid[] TaskIds)
    : ICommand<Result<MilestoneDto>>;

public sealed record RemoveMilestoneCommand(Guid ProjectId, Guid ActorId, Guid MilestoneId) : ICommand<Result>;

public sealed class ProjectMilestonesHandler(IProjectRepository projects, ITaskModuleApi tasks, IProjectsUnitOfWork unitOfWork)
    : IQueryHandler<GetMilestonesQuery, Result<IReadOnlyList<MilestoneDto>>>,
      ICommandHandler<SaveMilestoneCommand, Result<MilestoneDto>>, ICommandHandler<RemoveMilestoneCommand, Result>
{
    public async Task<Result<IReadOnlyList<MilestoneDto>>> Handle(GetMilestonesQuery request, CancellationToken ct)
    {
        var project = await projects.GetByIdAsync(request.ProjectId, ct, includeMilestones: true);
        if (project is null) return Result<IReadOnlyList<MilestoneDto>>.NotFound("Không tìm thấy dự án.");
        if (ProjectWriteAccess.RoleOf(project, request.ActorId) is null)
            return Result<IReadOnlyList<MilestoneDto>>.Forbidden("Bạn không phải thành viên của dự án.");
        var items = project.Milestones.OrderBy(m => m.DueDate).ThenBy(m => m.Id).Select(MilestoneDto.From).ToArray();
        return Result<IReadOnlyList<MilestoneDto>>.Success(items);
    }

    public async Task<Result<MilestoneDto>> Handle(SaveMilestoneCommand request, CancellationToken ct)
    {
        var project = await projects.GetByIdAsync(request.ProjectId, ct, includeMilestones: true);
        if (project is null) return Result<MilestoneDto>.NotFound("Không tìm thấy dự án.");
        if (!ProjectWriteAccess.IsManager(ProjectWriteAccess.RoleOf(project, request.ActorId)))
            return Result<MilestoneDto>.Forbidden("Chỉ Owner hoặc Admin được sửa mốc thời gian.");
        if (project.ArchivedAt.HasValue) return Result<MilestoneDto>.Conflict("Dự án đã lưu trữ.");
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 200
            || request.DueDate is not { } dueDate || dueDate == default
            || request.Status is not { } status || !Enum.IsDefined(status))
            return Result<MilestoneDto>.ValidationFailure("Cần tên (1–200 ký tự), hạn và trạng thái hợp lệ.");

        var taskIds = request.TaskIds.Distinct().ToArray();
        if (taskIds.Length > 0)
        {
            var matching = (await tasks.GetProjectTasksAsync(project.Id, ct)).Select(task => task.Id).ToHashSet();
            if (taskIds.Any(id => !matching.Contains(id)))
                return Result<MilestoneDto>.ValidationFailure("Công việc phải tồn tại và thuộc cùng dự án.");
        }

        var milestone = request.MilestoneId.HasValue
            ? project.Milestones.FirstOrDefault(m => m.Id == request.MilestoneId)
            : null;
        if (request.MilestoneId.HasValue && milestone is null)
            return Result<MilestoneDto>.NotFound("Không tìm thấy mốc thời gian.");

        if (milestone is null)
            milestone = project.AddMilestone(request.Name, dueDate, status, taskIds);
        else
            project.UpdateMilestone(milestone, request.Name, dueDate, status, taskIds);

        var saved = await ProjectWriteAccess.SaveAsync(unitOfWork, ct);
        return saved.IsSuccess ? Result<MilestoneDto>.Success(MilestoneDto.From(milestone))
            : Result<MilestoneDto>.Conflict(saved.Error!);
    }

    public async Task<Result> Handle(RemoveMilestoneCommand request, CancellationToken ct)
    {
        var project = await projects.GetByIdAsync(request.ProjectId, ct, includeMilestones: true);
        if (project is null) return Result.NotFound("Không tìm thấy dự án.");
        if (!ProjectWriteAccess.IsManager(ProjectWriteAccess.RoleOf(project, request.ActorId)))
            return Result.Forbidden("Chỉ Owner hoặc Admin được xóa mốc thời gian.");
        if (project.ArchivedAt.HasValue) return Result.Conflict("Dự án đã lưu trữ.");
        var milestone = project.Milestones.FirstOrDefault(m => m.Id == request.MilestoneId);
        if (milestone is null) return Result.NotFound("Không tìm thấy mốc thời gian.");
        project.RemoveMilestone(milestone);
        return await ProjectWriteAccess.SaveAsync(unitOfWork, ct);
    }
}
