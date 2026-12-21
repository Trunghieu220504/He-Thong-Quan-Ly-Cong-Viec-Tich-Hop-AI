using Application.Abstractions.CQRS;
using Identity.Contracts;
using Projects.Contracts;
using SharedKernel;
using TaskManagement.Application.Abstractions;
using TaskManagement.Domain.Entities;
using TaskManagement.Domain.Enums;

namespace TaskManagement.Application.Tasks.SetTaskParent;

public sealed record SetTaskParentCommand(Guid TaskId, Guid ActorId, Guid? ParentTaskId, int? Version)
    : ICommand<Result<TaskDto>>;

public sealed class SetTaskParentCommandHandler(
    ITaskRepository tasks, IProjectsModuleApi projects, IIdentityModuleApi identity,
    ITaskManagementUnitOfWork unitOfWork) : ICommandHandler<SetTaskParentCommand, Result<TaskDto>>
{
    public async Task<Result<TaskDto>> Handle(SetTaskParentCommand request, CancellationToken ct)
    {
        var task = await tasks.GetByIdAsync(request.TaskId, ct);
        if (task is null)
            return Result<TaskDto>.NotFound("Không tìm thấy công việc.");

        var access = await ProjectAccess.RequireAsync(projects, task.ProjectId, request.ActorId, write: true, ct);
        if (access.IsFailure)
            return ProjectAccess.ToFailure<TaskDto>(access);
        var version = TaskConcurrency.CheckVersion(task, request.Version);
        if (version.IsFailure)
            return ProjectAccess.ToFailure<TaskDto>(version);

        if (task.ParentTaskId != request.ParentTaskId)
        {
            var related = new Dictionary<Guid, ProjectTask>();
            var visited = new HashSet<Guid> { task.Id };
            for (var parentId = request.ParentTaskId; parentId is { } id;)
            {
                if (!visited.Add(id))
                    return Result<TaskDto>.ValidationFailure("Quan hệ công việc cha/con không được tạo vòng.");

                var parent = await tasks.GetByIdAsync(id, ct);
                if (parent is null || parent.ProjectId != task.ProjectId)
                    return Result<TaskDto>.ValidationFailure("Công việc cha phải tồn tại trong cùng dự án.");
                if (parent.Status == ProjectTaskStatus.Done && task.Status != ProjectTaskStatus.Done)
                    return Result<TaskDto>.Conflict("Không thể gắn công việc chưa xong dưới công việc đã hoàn thành.");

                related.Add(id, parent);
                parentId = parent.ParentTaskId;
            }

            if (task.ParentTaskId is { } previousId && !related.ContainsKey(previousId) &&
                await tasks.GetByIdAsync(previousId, ct) is { } previous)
                related.Add(previousId, previous);

            // Check all visited versions in the same save so concurrent moves cannot form a cycle.
            foreach (var ancestor in related.Values)
                ancestor.RecordHierarchyChange();
            var previousParentId = task.ParentTaskId;
            task.SetParent(request.ParentTaskId);
            unitOfWork.AddAuditEntry(TaskAuditEntry.Create(task.Id, request.ActorId, "task.parent.changed",
                previousParentId?.ToString(), task.ParentTaskId?.ToString()));
            var saved = await TaskConcurrency.SaveAsync(unitOfWork, ct);
            if (saved.IsFailure)
                return ProjectAccess.ToFailure<TaskDto>(saved);
        }

        var name = await TaskDtoMapper.GetDisplayNameAsync(identity, task.AssigneeId, ct);
        return Result<TaskDto>.Success(TaskDtoMapper.ToDto(task, name));
    }
}
