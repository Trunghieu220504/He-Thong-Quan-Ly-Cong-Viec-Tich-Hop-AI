using Application.Abstractions.CQRS;
using Projects.Contracts;
using SharedKernel;

namespace Dashboard.Application.Reports;

public sealed record GetWeeklyReportQuery(Guid ProjectId, Guid UserId, DateOnly Start, DateOnly End,
    string TimeZoneId, DateTimeOffset? AsOf) : IQuery<Result<WeeklyReport>>;

public sealed record WeeklyReport(Guid ProjectId, WeeklyReportPeriod Period, WeeklyReportSnapshot Snapshot);

public sealed record WeeklyReportSnapshot(IReadOnlyList<WeeklyReportTaskRow> Tasks,
    WeeklyReportTotals? Totals, IReadOnlyList<WeeklyReportWorkload>? Workload,
    IReadOnlyList<WeeklyReportBurndownDay>? Burndown, DateTimeOffset? HistoryAvailableFromUtc);

public sealed record WeeklyReportTotals(int ParentTasks, int Subtasks, int Completed, int Overdue,
    int? LowRisk, int? MediumRisk, int? HighRisk);

public sealed record WeeklyReportWorkload(Guid? AssigneeId, string? DisplayName, int TaskCount, double? RemainingHours);

public sealed record WeeklyReportBurndownDay(DateOnly Date, int? InScope, int? Completed, int? Remaining);

public interface IWeeklyReportSource
{
    // Read a single project through module contracts. An archived project returns NotFound.
    // Missing history or feature data stays null. An unavailable source returns Failure.
    Task<Result<WeeklyReportSnapshot>> ReadAsync(Guid projectId, WeeklyReportPeriod period, CancellationToken cancellationToken);
}

public sealed class GetWeeklyReportQueryHandler(IProjectsModuleApi projects, TimeProvider clock,
    IWeeklyReportSource? source = null) : IQueryHandler<GetWeeklyReportQuery, Result<WeeklyReport>>
{
    public async Task<Result<WeeklyReport>> Handle(GetWeeklyReportQuery request, CancellationToken cancellationToken)
    {
        if (!await projects.ProjectExistsAsync(request.ProjectId, cancellationToken))
            return Result<WeeklyReport>.NotFound("Không tìm thấy dự án.");
        if (await projects.GetMemberRoleAsync(request.ProjectId, request.UserId, cancellationToken) is null)
            return Result<WeeklyReport>.Forbidden("Bạn không phải thành viên của dự án này.");

        var period = WeeklyReportPeriod.Create(request.Start, request.End, request.TimeZoneId, request.AsOf, clock.GetUtcNow());
        if (period.IsFailure) return Result<WeeklyReport>.ValidationFailure(period.Error!);
        if (source is null) return Result<WeeklyReport>.Failure("Nguồn lịch sử báo cáo chưa sẵn sàng.");

        var snapshot = await source.ReadAsync(request.ProjectId, period.Value!, cancellationToken);
        return snapshot.ErrorType switch
        {
            ErrorType.None => Result<WeeklyReport>.Success(new(request.ProjectId, period.Value!, snapshot.Value!)),
            ErrorType.NotFound => Result<WeeklyReport>.NotFound(snapshot.Error!),
            ErrorType.Forbidden => Result<WeeklyReport>.Forbidden(snapshot.Error!),
            ErrorType.Validation => Result<WeeklyReport>.ValidationFailure(snapshot.Error!),
            _ => Result<WeeklyReport>.Failure(snapshot.Error!),
        };
    }
}
