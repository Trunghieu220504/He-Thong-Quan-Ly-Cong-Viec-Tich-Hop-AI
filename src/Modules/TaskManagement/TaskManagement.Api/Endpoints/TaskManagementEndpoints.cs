using System.Security.Claims;
using TaskManagement.Application.Tasks.UpdateTask;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using SharedKernel;
using TaskManagement.Application.Tasks.AssignTask;
using TaskManagement.Application.Tasks.ChangeTaskStatus;
using TaskManagement.Application.Tasks.CreateTask;
using TaskManagement.Application.Tasks.Collaboration;
using TaskManagement.Application.Tasks.DeleteTask;
using TaskManagement.Application.Tasks.GetProjectTasks;
using TaskManagement.Application.Tasks.GetTaskById;
using TaskManagement.Application.Tasks.SetTaskParent;

using TaskManagement.Domain.Entities;

namespace TaskManagement.Api.Endpoints;

public static partial class TaskManagementEndpoints
{
    public sealed record CreateTaskRequest(
        string Title, string? Description, string Priority, Guid? AssigneeId, DateTime? DueDate,
        double? EstimatedHours = null, int ProgressPercent = 0, string[]? Labels = null, IReadOnlyList<TaskChecklistItem>? Subtasks = null);

    // The handler checks project access before requiring a positive version; stale versions return 409.
    public sealed record UpdateTaskRequest(string Title, string? Description, string Priority, DateTime? DueDate,
        double? EstimatedHours, int ProgressPercent, int? Version = null, string[]? Labels = null, IReadOnlyList<TaskChecklistItem>? Subtasks = null);

    public sealed record ChangeTaskStatusRequest(string Status, int? Version = null);

    public sealed record AssignTaskRequest(Guid? AssigneeId, int? Version = null);
    public sealed record SetTaskParentRequest(Guid? ParentTaskId, int? Version = null);

    public static IEndpointRouteBuilder MapTaskManagementEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api").WithTags("Tasks").RequireAuthorization();
        MapProjectLabels(group);

        group.MapPost("/projects/{projectId:guid}/tasks", async (
            Guid projectId, CreateTaskRequest req, ClaimsPrincipal user, ISender sender, CancellationToken ct) =>
        {
            if (!TryGetUserId(user, out var userId)) return Results.Unauthorized();
            var result = await sender.Send(new CreateTaskCommand(
                projectId, userId, req.Title, req.Description, req.Priority, req.AssigneeId, req.DueDate,
                req.EstimatedHours, req.ProgressPercent, req.Labels, req.Subtasks), ct);
            return result.IsSuccess
                ? Results.Created($"/api/tasks/{result.Value!.Id}", result.Value)
                : ToProblem(result);
        });

        group.MapGet("/projects/{projectId:guid}/tasks", async (
            Guid projectId, ClaimsPrincipal user, ISender sender, CancellationToken ct,
            string? status = null, string? priority = null, Guid? assigneeId = null, string? search = null,
            DateTime? dueFrom = null, DateTime? dueTo = null, string? label = null, int page = 1, int pageSize = 50) =>
        {
            if (!TryGetUserId(user, out var userId)) return Results.Unauthorized();
            var result = await sender.Send(new GetProjectTasksQuery(projectId, userId, status, priority, assigneeId,
                search, dueFrom, dueTo, label, page, pageSize), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : ToProblem(result);
        });

        group.MapGet("/tasks/{taskId:guid}", async (
            Guid taskId, ClaimsPrincipal user, ISender sender, CancellationToken ct) =>
        {
            if (!TryGetUserId(user, out var userId)) return Results.Unauthorized();
            var result = await sender.Send(new GetTaskByIdQuery(taskId, userId), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : ToProblem(result);
        });

        group.MapPatch("/tasks/{taskId:guid}/parent", async (
            Guid taskId, SetTaskParentRequest req, ClaimsPrincipal user, ISender sender, CancellationToken ct) =>
        {
            if (!TryGetUserId(user, out var userId)) return Results.Unauthorized();
            var result = await sender.Send(new SetTaskParentCommand(taskId, userId, req.ParentTaskId, req.Version), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : ToProblem(result);
        });

        group.MapPatch("/tasks/{taskId:guid}/status", async (
            Guid taskId, ChangeTaskStatusRequest req, ClaimsPrincipal user, ISender sender, CancellationToken ct) =>
        {
            if (!TryGetUserId(user, out var userId)) return Results.Unauthorized();
            var result = await sender.Send(new ChangeTaskStatusCommand(taskId, userId, req.Status, req.Version), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : ToProblem(result);
        });

        group.MapPatch("/tasks/{taskId:guid}/assignee", async (
            Guid taskId, AssignTaskRequest req, ClaimsPrincipal user, ISender sender, CancellationToken ct) =>
        {
            if (!TryGetUserId(user, out var userId)) return Results.Unauthorized();
            var result = await sender.Send(new AssignTaskCommand(taskId, userId, req.AssigneeId, req.Version), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : ToProblem(result);
        });

        group.MapPut("/tasks/{taskId:guid}", async (Guid taskId, UpdateTaskRequest req, ClaimsPrincipal user, ISender sender, CancellationToken ct) =>
        {
            if (!TryGetUserId(user, out var userId)) return Results.Unauthorized();
            var result = await sender.Send(new UpdateTaskCommand(taskId, userId, req.Title, req.Description,
                req.Priority, req.DueDate, req.EstimatedHours, req.ProgressPercent, req.Version, req.Labels, req.Subtasks), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : ToProblem(result);
        });

        // Xóa mềm; chỉ Owner/Admin của dự án. Thành công trả 204, task không tồn tại hoặc đã xóa trả 404.
        group.MapDelete("/tasks/{taskId:guid}", async (
            Guid taskId, ClaimsPrincipal user, ISender sender, CancellationToken ct) =>
        {
            if (!TryGetUserId(user, out var userId)) return Results.Unauthorized();
            var result = await sender.Send(new DeleteTaskCommand(taskId, userId), ct);
            return result.IsSuccess ? Results.NoContent() : ToProblem(result);
        });

        group.MapGet("/tasks/{taskId:guid}/comments", async (
            Guid taskId, ClaimsPrincipal user, ISender sender, CancellationToken ct,
            int page = 1, int pageSize = 50) =>
        {
            if (!TryGetUserId(user, out var userId)) return Results.Unauthorized();
            var result = await sender.Send(new GetTaskCommentsQuery(taskId, userId, page, pageSize), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : ToProblem(result);
        });

        group.MapPost("/tasks/{taskId:guid}/comments", async (
            Guid taskId, CreateCommentRequest req, ClaimsPrincipal user, ISender sender, CancellationToken ct) =>
        {
            if (!TryGetUserId(user, out var userId)) return Results.Unauthorized();
            var result = await sender.Send(new CreateTaskCommentCommand(taskId, userId, req.Body), ct);
            return result.IsSuccess ? Results.Created($"/api/comments/{result.Value!.Id}", result.Value) : ToProblem(result);
        });

        group.MapPut("/comments/{commentId:guid}", async (
            Guid commentId, CreateCommentRequest req, ClaimsPrincipal user, ISender sender, CancellationToken ct) =>
        {
            if (!TryGetUserId(user, out var userId)) return Results.Unauthorized();
            var result = await sender.Send(new UpdateTaskCommentCommand(commentId, userId, req.Body), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : ToProblem(result);
        });

        group.MapDelete("/comments/{commentId:guid}", async (
            Guid commentId, ClaimsPrincipal user, ISender sender, CancellationToken ct) =>
        {
            if (!TryGetUserId(user, out var userId)) return Results.Unauthorized();
            var result = await sender.Send(new DeleteTaskCommentCommand(commentId, userId), ct);
            return result.IsSuccess ? Results.NoContent() : ToProblem(result);
        });

        group.MapGet("/tasks/{taskId:guid}/audit", async (
            Guid taskId, ClaimsPrincipal user, ISender sender, CancellationToken ct,
            int page = 1, int pageSize = 50) =>
        {
            if (!TryGetUserId(user, out var userId)) return Results.Unauthorized();
            var result = await sender.Send(new GetTaskAuditQuery(taskId, userId, page, pageSize), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : ToProblem(result);
        });
        MapTaskAttachments(group);
        return app;
    }

    public sealed record CreateCommentRequest(string Body);

    private static bool TryGetUserId(ClaimsPrincipal user, out Guid userId) =>
        Guid.TryParse(user.FindFirstValue("sub"), out userId);

    private static IResult ToProblem(Result result)
    {
        var status = result.ErrorType switch
        {
            ErrorType.NotFound => StatusCodes.Status404NotFound,
            ErrorType.Forbidden => StatusCodes.Status403Forbidden,
            ErrorType.Conflict => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status400BadRequest
        };
        return Results.Problem(detail: result.Error, statusCode: status);
    }
}
