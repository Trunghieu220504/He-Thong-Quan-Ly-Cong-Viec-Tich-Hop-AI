using SharedKernel;

namespace Dashboard.Application.Reports;

public sealed class WeeklyReportPeriod
{
    private WeeklyReportPeriod(DateOnly start, DateOnly end, TimeZoneInfo timeZone, DateTimeOffset asOfUtc,
        DateTimeOffset fromUtc, DateTimeOffset toUtcExclusive)
    {
        Start = start;
        End = end;
        TimeZone = timeZone;
        AsOfUtc = asOfUtc;
        FromUtc = fromUtc;
        ToUtcExclusive = toUtcExclusive;
    }

    public DateOnly Start { get; }
    public DateOnly End { get; }
    public TimeZoneInfo TimeZone { get; }
    public DateTimeOffset AsOfUtc { get; }
    public DateTimeOffset FromUtc { get; }
    public DateTimeOffset ToUtcExclusive { get; }

    public static Result<WeeklyReportPeriod> Create(DateOnly start, DateOnly end, string timeZoneId,
        DateTimeOffset? asOf, DateTimeOffset now)
    {
        if (end < start || end == DateOnly.MaxValue)
            return Result<WeeklyReportPeriod>.ValidationFailure("Khoảng ngày báo cáo không hợp lệ.");

        if (string.IsNullOrWhiteSpace(timeZoneId) || !TimeZoneInfo.TryFindSystemTimeZoneById(timeZoneId, out var timeZone))
            return Result<WeeklyReportPeriod>.ValidationFailure("Múi giờ báo cáo không hợp lệ.");

        var snapshotAt = (asOf ?? now).ToUniversalTime();
        if (snapshotAt > now)
            return Result<WeeklyReportPeriod>.ValidationFailure("Thời điểm thống kê không thể nằm trong tương lai.");

        var localStart = start.ToDateTime(TimeOnly.MinValue);
        var localEnd = end.AddDays(1).ToDateTime(TimeOnly.MinValue);
        if (timeZone.IsInvalidTime(localStart) || timeZone.IsInvalidTime(localEnd)
            || timeZone.IsAmbiguousTime(localStart) || timeZone.IsAmbiguousTime(localEnd))
            return Result<WeeklyReportPeriod>.ValidationFailure("Mốc đầu hoặc cuối khoảng ngày không xác định trong múi giờ này.");

        var fromUtc = TimeZoneInfo.ConvertTimeToUtc(localStart, timeZone);
        var toUtc = TimeZoneInfo.ConvertTimeToUtc(localEnd, timeZone);
        return Result<WeeklyReportPeriod>.Success(new(start, end, timeZone, snapshotAt, fromUtc, toUtc));
    }
}
