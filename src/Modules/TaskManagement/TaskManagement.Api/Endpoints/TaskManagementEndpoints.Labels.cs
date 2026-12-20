using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using TaskManagement.Application.Tasks.Labels;

namespace TaskManagement.Api.Endpoints;

public static partial class TaskManagementEndpoints
{
    public sealed record SaveProjectLabelRequest(string? Name);
    public sealed record SetTaskLabelRequest(bool? Assigned, int? Version);

    private static void MapProjectLabels(RouteGroupBuilder group)
    {
        var labels = group.MapGroup("/projects/{projectId:guid}/labels");
        labels.MapGet("", async (Guid projectId, ClaimsPrincipal user, ProjectLabelService service, CancellationToken ct) =>
        {
            if (!TryGetUserId(user, out var actor)) return Results.Unauthorized();
            var result = await service.ListAsync(projectId, actor, ct);
            return result.IsSuccess ? Results.Ok(result.Value) : ToProblem(result);
        });
        labels.MapPost("", async (Guid projectId, SaveProjectLabelRequest request, ClaimsPrincipal user,
            ProjectLabelService service, CancellationToken ct) =>
        {
            if (!TryGetUserId(user, out var actor)) return Results.Unauthorized();
            var result = await service.SaveAsync(projectId, actor, null, request.Name, ct);
            return result.IsSuccess ? Results.Created($"/api/projects/{projectId}/labels/{result.Value!.Id}", result.Value) : ToProblem(result);
        });
        labels.MapGet("/{labelId:guid}", async (Guid projectId, Guid labelId, ClaimsPrincipal user,
            ProjectLabelService service, CancellationToken ct) =>
        {
            if (!TryGetUserId(user, out var actor)) return Results.Unauthorized();
            var result = await service.GetAsync(projectId, actor, labelId, ct);
            return result.IsSuccess ? Results.Ok(result.Value) : ToProblem(result);
        });
        labels.MapPut("/{labelId:guid}", async (Guid projectId, Guid labelId, SaveProjectLabelRequest request,
            ClaimsPrincipal user, ProjectLabelService service, CancellationToken ct) =>
        {
            if (!TryGetUserId(user, out var actor)) return Results.Unauthorized();
            var result = await service.SaveAsync(projectId, actor, labelId, request.Name, ct);
            return result.IsSuccess ? Results.Ok(result.Value) : ToProblem(result);
        });
        labels.MapDelete("/{labelId:guid}", async (Guid projectId, Guid labelId, ClaimsPrincipal user,
            ProjectLabelService service, CancellationToken ct) =>
        {
            if (!TryGetUserId(user, out var actor)) return Results.Unauthorized();
            var result = await service.DeleteAsync(projectId, actor, labelId, ct);
            return result.IsSuccess ? Results.NoContent() : ToProblem(result);
        });

        group.MapPatch("/tasks/{taskId:guid}/labels/{labelId:guid}", async (
            Guid taskId, Guid labelId, SetTaskLabelRequest request, ClaimsPrincipal user,
            ProjectLabelService service, CancellationToken ct) =>
        {
            if (!TryGetUserId(user, out var actor)) return Results.Unauthorized();
            if (request.Assigned is not { } assigned) return Results.BadRequest();
            var result = await service.SetAssignmentAsync(taskId, actor, labelId, request.Version, assigned, ct);
            return result.IsSuccess ? Results.Ok(result.Value) : ToProblem(result);
        });
    }
}
