using Application.Abstractions.CQRS;
using SharedKernel;

namespace TaskManagement.Application.Tasks.Collaboration;

public sealed record UpdateTaskCommentCommand(Guid CommentId, Guid ActorId, string Body) : ICommand<Result<TaskCommentDto>>;
