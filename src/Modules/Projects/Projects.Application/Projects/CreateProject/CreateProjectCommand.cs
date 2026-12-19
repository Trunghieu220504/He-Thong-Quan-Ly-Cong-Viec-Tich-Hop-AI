using Application.Abstractions.CQRS;
using SharedKernel;

namespace Projects.Application.Projects.CreateProject;

public sealed record CreateProjectCommand(Guid OwnerId, string Name, string? Description, DateTime? StartDate = null, DateTime? EndDate = null)
    : ICommand<Result<Guid>>;
