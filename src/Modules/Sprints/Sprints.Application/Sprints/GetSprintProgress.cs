using Application.Abstractions.CQRS;
using Projects.Contracts;
using SharedKernel;
using Sprints.Application.Abstractions;
using Sprints.Contracts;

namespace Sprints.Application.Sprints;

public sealed record GetSprintProgressQuery(Guid SprintId, Guid ActorId, string TimeZone)
    : IQuery<Result<SprintProgressReport>>;
public sealed record GetSprintWorkloadQuery(Guid SprintId, Guid ActorId) : IQuery<Result<SprintWorkloadReport>>;

public sealed class GetSprintProgressHandler(
    ISprintRepository sprints, IProjectsModuleApi projects, ISprintProgressReadApi progress)
    : IQueryHandler<GetSprintProgressQuery, Result<SprintProgressReport>>,
      IQueryHandler<GetSprintWorkloadQuery, Result<SprintWorkloadReport>>
{
    public Task<Result<SprintProgressReport>> Handle(GetSprintProgressQuery request, CancellationToken ct) =>
        ReadAsync(request.SprintId, request.ActorId, async () =>
        {
            TimeZoneInfo zone;
            try { zone = TimeZoneInfo.FindSystemTimeZoneById(request.TimeZone); }
            catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
            {
                return Result<SprintProgressReport>.ValidationFailure("Múi giờ không hợp lệ.");
            }
            return Result<SprintProgressReport>.Success(await progress.GetProgressAsync(request.SprintId, zone, ct));
        }, ct);

    public Task<Result<SprintWorkloadReport>> Handle(GetSprintWorkloadQuery request, CancellationToken ct) =>
        ReadAsync(request.SprintId, request.ActorId, async () =>
        {
            var report = await progress.GetWorkloadAsync(request.SprintId, ct);
            return report is null
                ? Result<SprintWorkloadReport>.NotFound("Không tìm thấy sprint.")
                : Result<SprintWorkloadReport>.Success(report);
        }, ct);

    private async Task<Result<T>> ReadAsync<T>(Guid sprintId, Guid actorId, Func<Task<Result<T>>> read, CancellationToken ct)
    {
        var sprint = await sprints.GetByIdAsync(sprintId, ct);
        if (sprint is null) return Result<T>.NotFound("Không tìm thấy sprint.");
        if (await projects.GetMemberRoleAsync(sprint.ProjectId, actorId, ct) is null)
            return Result<T>.Forbidden("Bạn không phải thành viên của dự án này.");
        return await read();
    }
}
