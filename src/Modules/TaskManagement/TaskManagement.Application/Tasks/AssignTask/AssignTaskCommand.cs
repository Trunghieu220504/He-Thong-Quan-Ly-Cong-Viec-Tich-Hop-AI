using Application.Abstractions.CQRS;
using SharedKernel;

namespace TaskManagement.Application.Tasks.AssignTask;

/// <summary>
/// <paramref name="AssigneeId"/> = null nghĩa là bỏ gán. <paramref name="ExpectedVersion"/> là phiên bản công việc
/// client đã đọc; lệch với hiện tại thì trả Conflict, null thì không kiểm tra.
/// </summary>
public sealed record AssignTaskCommand(Guid TaskId, Guid ActorId, Guid? AssigneeId, int? ExpectedVersion = null)
    : ICommand<Result<TaskDto>>;
