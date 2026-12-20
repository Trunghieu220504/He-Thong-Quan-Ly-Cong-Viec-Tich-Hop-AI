using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Projects.Application.Projects;
using Projects.Application.Projects.AddMember;
using Projects.Application.Projects.CreateProject;
using Projects.Application.Projects.GetProjectById;
using Projects.Application.Projects.GetProjects;
using Projects.Domain.Entities;
using SharedKernel;

namespace Projects.Api.Endpoints;

public static class ProjectsEndpoints
{
    public sealed record ProjectRequest(string Name, string? Description, DateTime? StartDate, DateTime? EndDate);
    public sealed record AddMemberRequest(Guid? UserId, string Role, string? Email = null);
    public sealed record MemberRoleRequest(string Role);
    public sealed record MilestoneRequest(string Name, DateTime? DueDate, MilestoneStatus? Status, Guid[]? TaskIds);

    public static IEndpointRouteBuilder MapProjectsEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/projects").WithTags("Projects").RequireAuthorization();

        group.MapPost("/", async (ProjectRequest req, ClaimsPrincipal user, ISender sender, CancellationToken ct) =>
        {
            if (!TryGetUserId(user, out var userId)) return Results.Unauthorized();
            var result = await sender.Send(new CreateProjectCommand(userId, req.Name, req.Description, req.StartDate, req.EndDate), ct);
            return result.IsSuccess
                ? Results.Created($"/api/projects/{result.Value}", new { id = result.Value })
                : ToProblem(result);
        });

        group.MapGet("/", async (ClaimsPrincipal user, ISender sender, CancellationToken ct, int page = 1, int pageSize = 20, string? search = null) =>
        {
            if (!TryGetUserId(user, out var userId)) return Results.Unauthorized();
            var result = await sender.Send(new GetProjectsQuery(userId, page, pageSize, search), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : ToProblem(result);
        });

        group.MapGet("/{id:guid}", async (Guid id, ClaimsPrincipal user, ISender sender, CancellationToken ct) =>
        {
            if (!TryGetUserId(user, out var userId)) return Results.Unauthorized();
            var result = await sender.Send(new GetProjectByIdQuery(id, userId), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : ToProblem(result);
        });

        group.MapPut("/{id:guid}", async (Guid id, ProjectRequest req, ClaimsPrincipal user, ISender sender, CancellationToken ct) =>
        {
            if (!TryGetUserId(user, out var userId)) return Results.Unauthorized();
            var result = await sender.Send(new UpdateProjectCommand(id, userId, req.Name, req.Description, req.StartDate, req.EndDate), ct);
            return result.IsSuccess ? Results.NoContent() : ToProblem(result);
        });

        group.MapDelete("/{id:guid}", async (Guid id, ClaimsPrincipal user, ISender sender, CancellationToken ct) =>
        {
            if (!TryGetUserId(user, out var userId)) return Results.Unauthorized();
            var result = await sender.Send(new ArchiveProjectCommand(id, userId), ct);
            return result.IsSuccess ? Results.NoContent() : ToProblem(result);
        });

        group.MapPost("/{id:guid}/members", async (Guid id, AddMemberRequest req, ClaimsPrincipal user, ISender sender, CancellationToken ct) =>
        {
            if (!TryGetUserId(user, out var userId)) return Results.Unauthorized();
            var result = await sender.Send(new AddMemberCommand(id, userId, req.UserId, req.Role, req.Email), ct);
            return result.IsSuccess
                ? Results.Created($"/api/projects/{id}", new { projectId = id, userId = result.Value, role = req.Role })
                : ToProblem(result);
        });

        group.MapPatch("/{id:guid}/members/{memberId:guid}", async (Guid id, Guid memberId, MemberRoleRequest req, ClaimsPrincipal user, ISender sender, CancellationToken ct) =>
        {
            if (!TryGetUserId(user, out var userId)) return Results.Unauthorized();
            var result = await sender.Send(new ChangeMemberRoleCommand(id, userId, memberId, req.Role), ct);
            return result.IsSuccess ? Results.NoContent() : ToProblem(result);
        });

        group.MapDelete("/{id:guid}/members/{memberId:guid}", async (Guid id, Guid memberId, ClaimsPrincipal user, ISender sender, CancellationToken ct) =>
        {
            if (!TryGetUserId(user, out var userId)) return Results.Unauthorized();
            var result = await sender.Send(new RemoveMemberCommand(id, userId, memberId), ct);
            return result.IsSuccess ? Results.NoContent() : ToProblem(result);
        });

        var milestones = group.MapGroup("/{id:guid}/milestones");
        milestones.MapGet("/", async (Guid id, ClaimsPrincipal user, ISender sender, CancellationToken ct) =>
        {
            if (!TryGetUserId(user, out var userId)) return Results.Unauthorized();
            var result = await sender.Send(new GetMilestonesQuery(id, userId), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : ToProblem(result);
        });
        milestones.MapPost("/", async (Guid id, MilestoneRequest req, ClaimsPrincipal user, ISender sender, CancellationToken ct) =>
        {
            if (!TryGetUserId(user, out var userId)) return Results.Unauthorized();
            var result = await sender.Send(new SaveMilestoneCommand(id, userId, null, req.Name, req.DueDate, req.Status, req.TaskIds ?? []), ct);
            return result.IsSuccess ? Results.Created($"/api/projects/{id}/milestones", result.Value) : ToProblem(result);
        });
        milestones.MapPut("/{milestoneId:guid}", async (Guid id, Guid milestoneId, MilestoneRequest req, ClaimsPrincipal user, ISender sender, CancellationToken ct) =>
        {
            if (!TryGetUserId(user, out var userId)) return Results.Unauthorized();
            var result = await sender.Send(new SaveMilestoneCommand(id, userId, milestoneId, req.Name, req.DueDate, req.Status, req.TaskIds ?? []), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : ToProblem(result);
        });
        milestones.MapDelete("/{milestoneId:guid}", async (Guid id, Guid milestoneId, ClaimsPrincipal user, ISender sender, CancellationToken ct) =>
        {
            if (!TryGetUserId(user, out var userId)) return Results.Unauthorized();
            var result = await sender.Send(new RemoveMilestoneCommand(id, userId, milestoneId), ct);
            return result.IsSuccess ? Results.NoContent() : ToProblem(result);
        });

        return app;
    }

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
