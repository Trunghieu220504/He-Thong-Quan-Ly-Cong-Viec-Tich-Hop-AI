using Application.Abstractions.CQRS;
using SharedKernel;

namespace TaskManagement.Application.Tasks.Collaboration;

public sealed record DeleteTaskCommentCommand(Guid CommentId, Guid ActorId) : ICommand<Result>;
