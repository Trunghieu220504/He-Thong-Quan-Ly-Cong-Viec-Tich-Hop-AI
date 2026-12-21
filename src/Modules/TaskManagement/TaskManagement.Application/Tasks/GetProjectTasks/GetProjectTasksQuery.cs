using Application.Abstractions.CQRS;
using SharedKernel;

namespace TaskManagement.Application.Tasks.GetProjectTasks;

public sealed record GetProjectTasksQuery(
    Guid ProjectId,
    Guid UserId,
    string? Status = null,
    string? Priority = null,
    Guid? AssigneeId = null,
    string? Search = null,
    DateTime? DueFrom = null,
    DateTime? DueTo = null,
    string? Label = null,
    int Page = 1,
    int PageSize = 50)
    : IQuery<Result<PagedResult<TaskDto>>>
{
    internal static DateTime? NormalizeUtc(DateTime? date) => date is { } value
        ? value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc)
        : null;
}
