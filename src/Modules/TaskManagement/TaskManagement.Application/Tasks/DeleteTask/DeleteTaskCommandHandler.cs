using Application.Abstractions.CQRS;
using Projects.Contracts;
using SharedKernel;
using TaskManagement.Application.Abstractions;
using TaskManagement.Contracts.Events;
using TaskManagement.Domain.Entities;

namespace TaskManagement.Application.Tasks.DeleteTask;

public sealed class DeleteTaskCommandHandler(
    ITaskRepository tasks,
    ITaskManagementUnitOfWork unitOfWork,
    IProjectsModuleApi projects,
    IIntegrationEventOutbox outbox)
    : ICommandHandler<DeleteTaskCommand, Result>
{
    public async Task<Result> Handle(DeleteTaskCommand request, CancellationToken cancellationToken)
    {
        // Task không tồn tại hoặc đã xóa mềm đều được repository coi là không có.
        var task = await tasks.GetByIdAsync(request.TaskId, cancellationToken);
        if (task is null)
            return Result.NotFound("Không tìm thấy công việc.");

        var access = await ProjectAccess.RequireManagerAsync(
            projects, task.ProjectId, request.ActorId,
            "Chỉ Owner hoặc Admin của dự án mới được xóa công việc.", cancellationToken);
        if (access.IsFailure)
            return access;

        if (await tasks.HasChildrenAsync(task.Id, openOnly: false, cancellationToken))
            return Result.Conflict("Gỡ hoặc xóa các công việc con trước khi xóa công việc cha.");

        var deleted = task.Delete(request.ActorId);
        if (deleted.IsFailure)
            return Result.ValidationFailure(deleted.Error!);

        unitOfWork.AddAuditEntry(TaskAuditEntry.Create(task.Id, request.ActorId, "task.deleted", null, null));
        outbox.Enqueue(new TaskDeletedIntegrationEvent(Guid.NewGuid(), task.DeletedAt!.Value, task.Id, task.ProjectId));
        var saved = await TaskConcurrency.SaveAsync(unitOfWork, cancellationToken);
        if (saved.IsFailure) return saved;

        await outbox.DispatchAsync(cancellationToken);
        return Result.Success();
    }
}
