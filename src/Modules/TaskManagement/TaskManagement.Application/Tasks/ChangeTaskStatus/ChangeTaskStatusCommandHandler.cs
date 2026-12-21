using Application.Abstractions.CQRS;
using FluentValidation;
using Identity.Contracts;
using Projects.Contracts;
using SharedKernel;
using TaskManagement.Application.Abstractions;
using TaskManagement.Contracts.Events;
using TaskManagement.Domain.Entities;
using ContractStatus = TaskManagement.Contracts.ProjectTaskStatus;
using DomainStatus = TaskManagement.Domain.Enums.ProjectTaskStatus;

namespace TaskManagement.Application.Tasks.ChangeTaskStatus;

public sealed class ChangeTaskStatusCommandHandler(
    IValidator<ChangeTaskStatusCommand> validator,
    IProjectsModuleApi projects,
    IIdentityModuleApi identity,
    ITaskRepository tasks,
    ITaskManagementUnitOfWork unitOfWork,
    IIntegrationEventOutbox outbox)
    : ICommandHandler<ChangeTaskStatusCommand, Result<TaskDto>>
{
    public async Task<Result<TaskDto>> Handle(ChangeTaskStatusCommand request, CancellationToken cancellationToken)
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

        TaskParsing.TryParseStatus(request.Status, out var status);
        var previousStatus = task.Status;
        if (previousStatus != status && status == DomainStatus.Done &&
            await tasks.HasChildrenAsync(task.Id, openOnly: true, cancellationToken))
            return Result<TaskDto>.Conflict("Hoàn thành công việc con trước khi hoàn thành công việc cha.");

        if (previousStatus == DomainStatus.Done && status != DomainStatus.Done &&
            task.ParentTaskId is { } parentId)
        {
            var parent = await tasks.GetByIdAsync(parentId, cancellationToken);
            if (parent?.Status == DomainStatus.Done)
                return Result<TaskDto>.Conflict("Mở lại công việc cha trước khi mở lại công việc con.");
            parent?.RecordHierarchyChange();
        }

        var changed = task.ChangeStatus(status);
        if (changed.IsFailure)
            return Result<TaskDto>.ValidationFailure(changed.Error!);

        // Ghi sự kiện vào outbox TRƯỚC khi lưu để nó nằm chung transaction với task; gửi tức thì sau khi lưu xong.
        if (previousStatus != task.Status)
        {
            unitOfWork.AddAuditEntry(TaskAuditEntry.Create(task.Id, request.ActorId, "task.status.changed",
                previousStatus.ToString(), task.Status.ToString()));
            outbox.Enqueue(new TaskStatusChangedIntegrationEvent(
                Guid.NewGuid(), DateTime.UtcNow, task.Id, task.ProjectId, task.Title,
                ToContract(previousStatus), ToContract(task.Status), task.AssigneeId,
                task.CreatedBy, request.ActorId));
        }

        var saved = await TaskConcurrency.SaveAsync(unitOfWork, cancellationToken);
        if (saved.IsFailure)
            return ProjectAccess.ToFailure<TaskDto>(saved);

        await outbox.DispatchAsync(cancellationToken);

        var assigneeName = await TaskDtoMapper.GetDisplayNameAsync(identity, task.AssigneeId, cancellationToken);
        return Result<TaskDto>.Success(TaskDtoMapper.ToDto(task, assigneeName));
    }

    private static ContractStatus ToContract(DomainStatus status) => status switch
    {
        DomainStatus.Todo => ContractStatus.Todo,
        DomainStatus.InProgress => ContractStatus.InProgress,
        DomainStatus.Done => ContractStatus.Done,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unsupported task status.")
    };
}
