using Application.Abstractions.CQRS;
using SharedKernel;

namespace TaskManagement.Application.Tasks.DeleteTask;

/// <summary>Xóa mềm một công việc; chỉ Owner hoặc Admin của dự án chứa công việc được thực hiện.</summary>
public sealed record DeleteTaskCommand(Guid TaskId, Guid ActorId) : ICommand<Result>;
