using Application.Abstractions.CQRS;
using FluentValidation;
using Identity.Contracts;
using Projects.Contracts;
using SharedKernel;
using TaskManagement.Application.Abstractions;
using TaskManagement.Contracts.Events;
using TaskManagement.Domain.Entities;

namespace TaskManagement.Application.Tasks.AssignTask;

public sealed class AssignTaskCommandHandler(
    IValidator<AssignTaskCommand> validator,
    IProjectsModuleApi projects,
    IIdentityModuleApi identity,
    ITaskRepository tasks,
    ITaskManagementUnitOfWork unitOfWork,
    IIntegrationEventOutbox outbox)
    : ICommandHandler<AssignTaskCommand, Result<TaskDto>>
{
    public async Task<Result<TaskDto>> Handle(AssignTaskCommand request, CancellationToken cancellationToken)
    {
        var validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
            return Result<TaskDto>.ValidationFailure(string.Join("; ", validation.Errors.Select(e => e.ErrorMessage)));

        var task = await tasks.GetByIdAsync(request.TaskId, cancellationToken);
        if (task is null)
            return Result<TaskDto>.NotFound("Không tìm thấy công việc.");

        var access = await ProjectAccess.RequireAsync(projects, task.ProjectId, request.ActorId, write: true, cancellationToken);
        if (access.IsFailure)
            return ProjectAccess.ToFailure<TaskDto>(access);

        var version = TaskConcurrency.CheckVersion(task, request.ExpectedVersion);
        if (version.IsFailure)
            return ProjectAccess.ToFailure<TaskDto>(version);

        if (request.AssigneeId is { } assigneeId)
        {
            var assignee = await ProjectAccess.RequireAssigneeIsMemberAsync(projects, task.ProjectId, assigneeId, cancellationToken);
            if (assignee.IsFailure)
                return ProjectAccess.ToFailure<TaskDto>(assignee);
        }

        var previousAssigneeId = task.AssigneeId;
        var assigned = task.Assign(request.AssigneeId);
        if (assigned.IsFailure)
            return Result<TaskDto>.ValidationFailure(assigned.Error!);

        // Ghi sự kiện vào outbox TRƯỚC khi lưu để nó nằm chung transaction với task; gửi tức thì sau khi lưu xong.
        if (previousAssigneeId != task.AssigneeId)
        {
            unitOfWork.AddAuditEntry(TaskAuditEntry.Create(task.Id, request.ActorId, "task.assignee.changed",
                previousAssigneeId?.ToString(), task.AssigneeId?.ToString()));
            outbox.Enqueue(new TaskAssignedIntegrationEvent(
                Guid.NewGuid(), DateTime.UtcNow, task.Id, task.ProjectId, task.Title,
                task.AssigneeId, previousAssigneeId, request.ActorId));
        }

        var saved = await TaskConcurrency.SaveAsync(unitOfWork, cancellationToken);
        if (saved.IsFailure)
            return ProjectAccess.ToFailure<TaskDto>(saved);

        await outbox.DispatchAsync(cancellationToken);

        var assigneeName = await TaskDtoMapper.GetDisplayNameAsync(identity, task.AssigneeId, cancellationToken);
        return Result<TaskDto>.Success(TaskDtoMapper.ToDto(task, assigneeName));
    }
}
