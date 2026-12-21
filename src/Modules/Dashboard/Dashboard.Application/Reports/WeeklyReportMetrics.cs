using System.Globalization;

namespace Dashboard.Application.Reports;

public sealed record WeeklyReportMetric(string Type, string? Group, string Name, string? Value);

public static class WeeklyReportMetrics
{
    public static IEnumerable<WeeklyReportMetric> Rows(WeeklyReport report)
    {
        var snapshot = report.Snapshot;
        yield return new("period", null, "Thời điểm chốt số liệu", LocalTime(snapshot.SnapshotAsOfUtc, report.Period.TimeZone));
        yield return new("period", null, "Lịch sử ghi nhận từ", LocalTime(snapshot.HistoryAvailableFromUtc, report.Period.TimeZone));

        if (snapshot.Totals is { } totals)
        {
            yield return new("totals", null, "Việc cấp cao nhất", Number(totals.ParentTasks));
            yield return new("totals", null, "Việc con", Number(totals.Subtasks));
            yield return new("totals", null, "Hoàn thành", Number(totals.Completed));
            yield return new("totals", null, "Quá hạn", Number(totals.Overdue));
            yield return new("totals", null, "Rủi ro thấp", Number(totals.LowRisk));
            yield return new("totals", null, "Rủi ro trung bình", Number(totals.MediumRisk));
            yield return new("totals", null, "Rủi ro cao", Number(totals.HighRisk));
            yield return new("totals", null, "Chưa có đánh giá rủi ro", Number(totals.TasksWithoutRisk));
        }

        foreach (var row in snapshot.Workload ?? [])
        {
            var group = row.DisplayName ?? row.AssigneeId?.ToString() ?? "Chưa giao";
            yield return new("workload", group, "Số việc", Number(row.TaskCount));
            yield return new("workload", group, "Giờ còn lại đã biết", Number(row.RemainingHours));
            yield return new("workload", group, "Số việc thiếu giờ ước tính", Number(row.WorkItemsWithUnknownHours));
        }

        if (snapshot.Burndown is null)
            yield return new("burndown", null, "Lịch sử Sprint trong khoảng chọn", null);
        else
            foreach (var row in snapshot.Burndown)
            {
                var group = FormattableString.Invariant($"{row.SprintName ?? row.SprintId?.ToString()} / {row.Date:yyyy-MM-dd}");
                yield return new("burndown", group, "Trong phạm vi", Number(row.InScope));
                yield return new("burndown", group, "Đã hoàn thành", Number(row.Completed));
                yield return new("burndown", group, "Còn lại", Number(row.Remaining));
            }
    }

    private static string? Number(int? value) => value?.ToString(CultureInfo.InvariantCulture);
    private static string? Number(double? value) => value?.ToString(CultureInfo.InvariantCulture);

    private static string? LocalTime(DateTimeOffset? value, TimeZoneInfo zone) => value is { } timestamp
        ? TimeZoneInfo.ConvertTime(timestamp, zone).ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture)
        : null;
}
