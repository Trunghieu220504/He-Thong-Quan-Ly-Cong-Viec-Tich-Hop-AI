using Application.Abstractions.CQRS;
using SharedKernel;

namespace TaskManagement.Application.Tasks.ChangeTaskStatus;

/// <param name="ExpectedVersion">Phiên bản công việc client đã đọc; lệch với hiện tại thì Conflict, null thì không kiểm tra.</param>
public sealed record ChangeTaskStatusCommand(Guid TaskId, Guid ActorId, string Status, int? ExpectedVersion = null)
    : ICommand<Result<TaskDto>>;
