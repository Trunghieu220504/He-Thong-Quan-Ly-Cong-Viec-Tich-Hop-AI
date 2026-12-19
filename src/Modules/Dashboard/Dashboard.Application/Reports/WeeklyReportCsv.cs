using System.Globalization;
using System.Text;

namespace Dashboard.Application.Reports;

public sealed record WeeklyReportTaskRow(Guid Id, Guid? ParentId, string Title, string? Assignee,
    string Status, DateTimeOffset? DueAt, double? EstimatedHours, double? ProgressPercent, string? Risk)
{
    public IReadOnlyList<string?> ToCells(WeeklyReportPeriod period, string deadlineFormat = "yyyy-MM-dd'T'HH:mm:sszzz")
    {
        var deadline = DueAt is { } due ? TimeZoneInfo.ConvertTime(due, period.TimeZone) : (DateTimeOffset?)null;
        return [Id.ToString(), ParentId?.ToString(), Title, Assignee, Status,
            deadline?.ToString(deadlineFormat, CultureInfo.InvariantCulture),
            EstimatedHours?.ToString(CultureInfo.InvariantCulture), ProgressPercent?.ToString(CultureInfo.InvariantCulture), Risk];
    }
}

public static class WeeklyReportCsv
{
    public const string ContentType = "text/csv; charset=utf-8";

    public static async Task WriteAsync(Stream destination, WeeklyReportPeriod period,
        IAsyncEnumerable<WeeklyReportTaskRow> rows, CancellationToken cancellationToken = default)
    {
        // Write the UTF-8 signature for Excel and leave the caller's response stream open.
        await using var writer = new StreamWriter(destination, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true),
            leaveOpen: true) { NewLine = "\r\n" };
        await writer.WriteLineAsync("task_id,parent_id,title,assignee,status,due_at,estimated_hours,progress_percent,risk"
            .AsMemory(), cancellationToken);

        await foreach (var row in rows.WithCancellation(cancellationToken))
        {
            var cells = row.ToCells(period);
            var line = string.Join(',', cells.Select((value, column) => column is 2 or 3 or 4 or 8 ? EncodeText(value) : value));
            await writer.WriteLineAsync(line.AsMemory(), cancellationToken);
        }

        await writer.FlushAsync(cancellationToken);
    }

    private static string EncodeText(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;

        var meaningful = value.AsSpan().TrimStart();
        if (value[0] is '\t' or '\r' or '\n' || (!meaningful.IsEmpty && meaningful[0] is '=' or '+' or '-' or '@'
            or '＝' or '＋' or '－' or '＠'))
            value = "'" + value;

        return '"' + value.Replace("\"", "\"\"", StringComparison.Ordinal) + '"';
    }
}
