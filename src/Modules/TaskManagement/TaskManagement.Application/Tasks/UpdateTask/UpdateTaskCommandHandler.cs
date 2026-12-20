using Application.Abstractions.CQRS;
using Identity.Contracts;
using Projects.Contracts;
using SharedKernel;
using TaskManagement.Application.Abstractions;
using TaskManagement.Application.Tasks.Collaboration;
using TaskManagement.Domain.Entities;
namespace TaskManagement.Application.Tasks.UpdateTask;
public sealed class UpdateTaskCommandHandler(ITaskRepository tasks, ITaskManagementUnitOfWork unitOfWork,
    IProjectsModuleApi projects, IIdentityModuleApi identity) : ICommandHandler<UpdateTaskCommand, Result<TaskDto>>
{
    public async Task<Result<TaskDto>> Handle(UpdateTaskCommand request, CancellationToken ct)
    {
        var task = await tasks.GetByIdAsync(request.TaskId, ct);
        if (task is null) return Result<TaskDto>.NotFound("Không tìm thấy task.");
        var access = await ProjectAccess.RequireAsync(projects, task.ProjectId, request.ActorId, true, ct);
        if (access.IsFailure) return ProjectAccess.ToFailure<TaskDto>(access);
        var version = TaskConcurrency.CheckVersion(task, request.ExpectedVersion);
        if (version.IsFailure) return ProjectAccess.ToFailure<TaskDto>(version);
        if (!TaskParsing.TryParsePriority(request.Priority, out var priority))
            return Result<TaskDto>.ValidationFailure("Mức ưu tiên không hợp lệ.");
        var before = TaskAuditChanges.Capture(task);
        var previousLabels = task.Labels;
        var updated = task.Update(request.Title, request.Description, priority, request.DueDate,
            request.EstimatedHours, request.ProgressPercent, request.Labels, request.Subtasks);
        if (updated.IsFailure) return Result<TaskDto>.ValidationFailure(updated.Error!);
        if (before.Version != task.Version)
            unitOfWork.AddAuditEntry(TaskAuditEntry.Create(task.Id, request.ActorId, "task.updated",
                before.Serialize(), TaskAuditChanges.Capture(task).Serialize()));
        if (!previousLabels.SequenceEqual(task.Labels))
            unitOfWork.AddAuditEntry(TaskAuditChanges.LabelsChanged(task, request.ActorId, previousLabels));
        var saved = await TaskConcurrency.SaveAsync(unitOfWork, ct);
        if (saved.IsFailure) return ProjectAccess.ToFailure<TaskDto>(saved);
        return Result<TaskDto>.Success(TaskDtoMapper.ToDto(task, await TaskDtoMapper.GetDisplayNameAsync(identity, task.AssigneeId, ct)));
    }
}
