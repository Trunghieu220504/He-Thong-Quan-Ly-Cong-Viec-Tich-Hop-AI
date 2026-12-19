using Application.Abstractions.CQRS;
using SharedKernel;

namespace TaskManagement.Application.Tasks.Collaboration;

public sealed record CreateTaskCommentCommand(Guid TaskId, Guid ActorId, string Body) : ICommand<Result<TaskCommentDto>>;
