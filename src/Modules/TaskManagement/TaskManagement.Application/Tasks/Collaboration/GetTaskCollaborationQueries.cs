using Application.Abstractions.CQRS;
using SharedKernel;

namespace TaskManagement.Application.Tasks.Collaboration;

public sealed record GetTaskCommentsQuery(Guid TaskId, Guid ActorId, int Page = 1, int PageSize = 50)
    : IQuery<Result<TaskCommentPage>>;

public sealed record GetTaskAuditQuery(Guid TaskId, Guid ActorId, int Page = 1, int PageSize = 50)
    : IQuery<Result<IReadOnlyList<TaskAuditDto>>>;
