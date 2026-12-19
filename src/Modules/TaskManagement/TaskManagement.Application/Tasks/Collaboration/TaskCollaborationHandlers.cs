using Application.Abstractions.CQRS;
using Projects.Contracts;
using SharedKernel;
using TaskManagement.Application.Abstractions;
using TaskManagement.Domain.Entities;

namespace TaskManagement.Application.Tasks.Collaboration;

internal static class TaskCollaborationMapper
{
    public static TaskCommentDto ToDto(TaskComment x) => new(x.Id, x.TaskId, x.AuthorId, x.Body, x.CreatedAtUtc, x.UpdatedAtUtc);
    public static TaskAuditDto ToDto(TaskAuditEntry x) => new(x.Id, x.TaskId, x.ActorId, x.Action, x.BeforeValue, x.AfterValue, x.CreatedAtUtc);
}

public sealed class CreateTaskCommentCommandHandler(
    ITaskRepository tasks,
    ITaskCollaborationRepository collaboration,
    IProjectsModuleApi projects,
    ITaskManagementUnitOfWork unitOfWork) : ICommandHandler<CreateTaskCommentCommand, Result<TaskCommentDto>>
{
    public async Task<Result<TaskCommentDto>> Handle(CreateTaskCommentCommand request, CancellationToken ct)
    {
        var task = await tasks.GetByIdAsync(request.TaskId, ct);
        if (task is null) return Result<TaskCommentDto>.NotFound("Không tìm thấy task.");
        var access = await ProjectAccess.RequireAsync(projects, task.ProjectId, request.ActorId, write: true, ct);
        if (access.IsFailure) return ProjectAccess.ToFailure<TaskCommentDto>(access);
        var created = TaskComment.Create(task.Id, request.ActorId, request.Body);
        if (created.IsFailure) return Result<TaskCommentDto>.ValidationFailure(created.Error!);
        collaboration.Add(created.Value!);
        collaboration.Add(TaskAuditEntry.Create(task.Id, request.ActorId, "comment.created", null, created.Value!.Body));
        await unitOfWork.SaveChangesAsync(ct);
        return Result<TaskCommentDto>.Success(TaskCollaborationMapper.ToDto(created.Value!));
    }
}

public sealed class UpdateTaskCommentCommandHandler(
    ITaskCollaborationRepository collaboration,
    ITaskRepository tasks,
    IProjectsModuleApi projects,
    ITaskManagementUnitOfWork unitOfWork) : ICommandHandler<UpdateTaskCommentCommand, Result<TaskCommentDto>>
{
    public async Task<Result<TaskCommentDto>> Handle(UpdateTaskCommentCommand request, CancellationToken ct)
    {
        var comment = await collaboration.GetCommentAsync(request.CommentId, ct);
        if (comment is null || comment.IsDeleted) return Result<TaskCommentDto>.NotFound("Không tìm thấy bình luận.");
        var task = await tasks.GetByIdAsync(comment.TaskId, ct);
        if (task is null) return Result<TaskCommentDto>.NotFound("Không tìm thấy task.");
        var access = await ProjectAccess.RequireAsync(projects, task.ProjectId, request.ActorId, write: true, ct);
        if (access.IsFailure) return ProjectAccess.ToFailure<TaskCommentDto>(access);
        var role = await projects.GetMemberRoleAsync(task.ProjectId, request.ActorId, ct);
        var canEdit = comment.AuthorId == request.ActorId
            || string.Equals(role, "Owner", StringComparison.OrdinalIgnoreCase)
            || string.Equals(role, "Admin", StringComparison.OrdinalIgnoreCase);
        if (!canEdit) return Result<TaskCommentDto>.Forbidden("Bạn không có quyền sửa bình luận này.");
        var before = comment.Body;
        var updated = comment.Update(request.Body);
        if (updated.IsFailure) return Result<TaskCommentDto>.ValidationFailure(updated.Error!);
        collaboration.Add(TaskAuditEntry.Create(task.Id, request.ActorId, "comment.updated", before, comment.Body));
        await unitOfWork.SaveChangesAsync(ct);
        return Result<TaskCommentDto>.Success(TaskCollaborationMapper.ToDto(comment));
    }
}

public sealed class DeleteTaskCommentCommandHandler(
    ITaskCollaborationRepository collaboration,
    ITaskRepository tasks,
    IProjectsModuleApi projects,
    ITaskManagementUnitOfWork unitOfWork) : ICommandHandler<DeleteTaskCommentCommand, Result>
{
    public async Task<Result> Handle(DeleteTaskCommentCommand request, CancellationToken ct)
    {
        var comment = await collaboration.GetCommentAsync(request.CommentId, ct);
        if (comment is null || comment.IsDeleted) return Result.NotFound("Không tìm thấy bình luận.");
        var task = await tasks.GetByIdAsync(comment.TaskId, ct);
        if (task is null) return Result.NotFound("Không tìm thấy task.");
        var access = await ProjectAccess.RequireAsync(projects, task.ProjectId, request.ActorId, write: true, ct);
        if (access.IsFailure) return access;
        var role = await projects.GetMemberRoleAsync(task.ProjectId, request.ActorId, ct);
        var canDelete = comment.AuthorId == request.ActorId
            || string.Equals(role, "Owner", StringComparison.OrdinalIgnoreCase)
            || string.Equals(role, "Admin", StringComparison.OrdinalIgnoreCase);
        if (!canDelete) return Result.Forbidden("Bạn không có quyền xóa bình luận này.");
        var before = comment.Body;
        comment.Delete();
        collaboration.Add(TaskAuditEntry.Create(task.Id, request.ActorId, "comment.deleted", before, null));
        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success();
    }
}

public sealed class GetTaskCommentsQueryHandler(
    ITaskRepository tasks,
    ITaskCollaborationRepository collaboration,
    IProjectsModuleApi projects) : IQueryHandler<GetTaskCommentsQuery, Result<TaskCommentPage>>
{
    public async Task<Result<TaskCommentPage>> Handle(GetTaskCommentsQuery request, CancellationToken ct)
    {
        if (request.Page < 1 || request.PageSize is < 1 or > 100)
            return Result<TaskCommentPage>.ValidationFailure("Phân trang không hợp lệ.");
        var task = await tasks.GetByIdAsync(request.TaskId, ct);
        if (task is null) return Result<TaskCommentPage>.NotFound("Không tìm thấy task.");
        var access = await ProjectAccess.RequireAsync(projects, task.ProjectId, request.ActorId, write: false, ct);
        if (access.IsFailure) return ProjectAccess.ToFailure<TaskCommentPage>(access);
        var items = await collaboration.GetCommentsAsync(task.Id, request.Page, request.PageSize, ct);
        var count = await collaboration.CountCommentsAsync(task.Id, ct);
        return Result<TaskCommentPage>.Success(new TaskCommentPage(items.Select(TaskCollaborationMapper.ToDto).ToList(), request.Page, request.PageSize, count));
    }
}

public sealed class GetTaskAuditQueryHandler(
    ITaskRepository tasks,
    ITaskCollaborationRepository collaboration,
    IProjectsModuleApi projects) : IQueryHandler<GetTaskAuditQuery, Result<IReadOnlyList<TaskAuditDto>>>
{
    public async Task<Result<IReadOnlyList<TaskAuditDto>>> Handle(GetTaskAuditQuery request, CancellationToken ct)
    {
        if (request.Page < 1 || request.PageSize is < 1 or > 100)
            return Result<IReadOnlyList<TaskAuditDto>>.ValidationFailure("Phân trang không hợp lệ.");
        var task = await tasks.GetByIdAsync(request.TaskId, ct);
        if (task is null) return Result<IReadOnlyList<TaskAuditDto>>.NotFound("Không tìm thấy task.");
        var access = await ProjectAccess.RequireAsync(projects, task.ProjectId, request.ActorId, write: false, ct);
        if (access.IsFailure) return ProjectAccess.ToFailure<IReadOnlyList<TaskAuditDto>>(access);
        var entries = await collaboration.GetAuditAsync(task.Id, request.Page, request.PageSize, ct);
        return Result<IReadOnlyList<TaskAuditDto>>.Success(entries.Select(TaskCollaborationMapper.ToDto).ToList());
    }
}
