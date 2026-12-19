using System.Text;
using Dashboard.Application.Reports;

namespace Dashboard.Tests;

public sealed class WeeklyReportExportTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ResolvesInclusiveLocalDatesToExclusiveUtcEndAcrossDaylightSaving()
    {
        var day = new DateOnly(2026, 3, 8);
        var result = WeeklyReportPeriod.Create(day, day, "America/New_York", null, Now);

        Assert.True(result.IsSuccess);
        Assert.Equal(new DateTimeOffset(2026, 3, 8, 5, 0, 0, TimeSpan.Zero), result.Value!.FromUtc);
        Assert.Equal(new DateTimeOffset(2026, 3, 9, 4, 0, 0, TimeSpan.Zero), result.Value.ToUtcExclusive);
        Assert.Equal(Now, result.Value.AsOfUtc);
    }

    [Fact]
    public void RejectsInvertedDatesUnknownTimeZoneAndFutureStatisticTime()
    {
        var day = new DateOnly(2026, 12, 19);
        Assert.True(WeeklyReportPeriod.Create(day, day.AddDays(-1), "UTC", null, Now).IsFailure);
        Assert.True(WeeklyReportPeriod.Create(day, day, "Missing/Zone", null, Now).IsFailure);
        Assert.True(WeeklyReportPeriod.Create(day, day, "UTC", Now.AddMinutes(1), Now).IsFailure);
    }

    [Fact]
    public async Task ExportsAllRowsAndEncodesVietnameseAndFormulaLikeCells()
    {
        var day = new DateOnly(2026, 12, 19);
        var period = WeeklyReportPeriod.Create(day, day, "Asia/Ho_Chi_Minh", null, Now).Value!;
        await using var stream = new MemoryStream();
        await WeeklyReportCsv.WriteAsync(stream, period, Rows());

        var output = Encoding.UTF8.GetString(stream.ToArray());
        Assert.StartsWith("\uFEFFtask_id,parent_id,title,assignee", output, StringComparison.Ordinal);
        Assert.Contains("\"Kiểm thử, \"\"báo cáo\"\"\"", output, StringComparison.Ordinal);
        Assert.Contains("\"'  =4+2\"", output, StringComparison.Ordinal);
        Assert.Contains("2026-12-19T19:00:00+07:00,7.5,20.5", output, StringComparison.Ordinal);
        Assert.Contains("Công việc 124", output, StringComparison.Ordinal);
        Assert.Equal(126, output.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);
    }

    private static async IAsyncEnumerable<WeeklyReportTaskRow> Rows()
    {
        await Task.Yield();
        for (var index = 0; index < 125; index++)
            yield return new WeeklyReportTaskRow(Guid.NewGuid(), null,
                index == 0 ? "Kiểm thử, \"báo cáo\"" : $"Công việc {index}", "  =4+2", "Open", Now, 7.5, 20.5, null);
    }
}
