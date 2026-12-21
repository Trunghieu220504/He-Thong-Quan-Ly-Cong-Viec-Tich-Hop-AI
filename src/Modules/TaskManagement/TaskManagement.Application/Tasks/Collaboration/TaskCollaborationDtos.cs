namespace TaskManagement.Application.Tasks.Collaboration;

public sealed record TaskCommentDto(Guid Id, Guid TaskId, Guid AuthorId, string Body, DateTime CreatedAtUtc, DateTime UpdatedAtUtc);
public sealed record TaskAuditDto(Guid Id, Guid TaskId, Guid ActorId, string Action, string? BeforeValue, string? AfterValue, DateTime CreatedAtUtc);
public sealed record TaskCommentPage(IReadOnlyList<TaskCommentDto> Items, int Page, int PageSize, int TotalCount);
