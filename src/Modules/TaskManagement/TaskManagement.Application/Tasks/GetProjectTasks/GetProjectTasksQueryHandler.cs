using Application.Abstractions.CQRS;
using FluentValidation;
using Identity.Contracts;
using Projects.Contracts;
using SharedKernel;
using TaskManagement.Application.Abstractions;
using TaskManagement.Domain.Enums;

namespace TaskManagement.Application.Tasks.GetProjectTasks;

public sealed class GetProjectTasksQueryHandler(
    IValidator<GetProjectTasksQuery> validator,
    IProjectsModuleApi projects,
    IIdentityModuleApi identity,
    ITaskRepository tasks)
    : IQueryHandler<GetProjectTasksQuery, Result<PagedResult<TaskDto>>>
{
    public async Task<Result<PagedResult<TaskDto>>> Handle(GetProjectTasksQuery request, CancellationToken cancellationToken)
    {
        var validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
            return Result<PagedResult<TaskDto>>.ValidationFailure(
                string.Join("; ", validation.Errors.Select(e => e.ErrorMessage)));

        var access = await ProjectAccess.RequireAsync(projects, request.ProjectId, request.UserId, write: false, cancellationToken);
        if (access.IsFailure)
            return ProjectAccess.ToFailure<PagedResult<TaskDto>>(access);

        ProjectTaskStatus? status = null;
        if (request.Status is not null && TaskParsing.TryParseStatus(request.Status, out var parsed))
            status = parsed;

        TaskPriority? priority = null;
        if (request.Priority is not null && TaskParsing.TryParsePriority(request.Priority, out var parsedPriority))
            priority = parsedPriority;

        IReadOnlyDictionary<Guid, UserSummary>? assignees = null;
        Guid[]? searchAssignees = null;
        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var assigned = await tasks.GetAssignedUserIdsAsync(request.ProjectId, cancellationToken);
            assignees = await identity.GetUserSummariesAsync(assigned, cancellationToken);
            searchAssignees = assignees.Where(pair => pair.Value.DisplayName?.Contains(
                request.Search.Trim(), StringComparison.OrdinalIgnoreCase) == true).Select(pair => pair.Key).ToArray();
        }

        var (items, total) = await tasks.GetPageByProjectAsync(
            request.ProjectId, status, priority, request.AssigneeId, request.Search,
            GetProjectTasksQuery.NormalizeUtc(request.DueFrom), GetProjectTasksQuery.NormalizeUtc(request.DueTo),
            request.Label, request.Page, request.PageSize, cancellationToken, searchAssignees);

        var assigneeIds = items.Select(task => task.AssigneeId).OfType<Guid>().Distinct().ToArray();
        assignees ??= assigneeIds.Length == 0
            ? null
            : await identity.GetUserSummariesAsync(assigneeIds, cancellationToken);

        var dtos = items
            .Select(t => TaskDtoMapper.ToDto(t, t.AssigneeId is { } id ? assignees?.GetValueOrDefault(id)?.DisplayName : null))
            .ToList();

        return Result<PagedResult<TaskDto>>.Success(
            new PagedResult<TaskDto>(dtos, request.Page, request.PageSize, total));
    }
}
