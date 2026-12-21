using System.Globalization;
using System.Text;
using Dashboard.Application.Reports;
using PdfSharp;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;

namespace Dashboard.Api.Reports;

public static class WeeklyReportPdf
{
    public const string ContentType = "application/pdf";
    private const string FontName = "Noto Sans";
    private const double Left = 34;
    private const double Bottom = 558;
    private const double Padding = 4;
    private const double LineHeight = 12;
    private static readonly (string Heading, double Width)[] TaskColumns =
    [
        ("Mã task", 82), ("Mã task cha", 82), ("Công việc", 151), ("Người được giao", 96),
        ("Trạng thái", 62), ("Hạn chót", 108), ("Giờ dự kiến", 56), ("Tiến độ (%)", 58), ("Rủi ro", 51),
    ];
    private static readonly (string Heading, double Width)[] MetricColumns =
    [
        ("Loại số liệu", 100), ("Nhóm", 225), ("Chỉ số", 230), ("Giá trị", 191),
    ];
    private static readonly Lazy<XFont> BodyFont = new(() =>
    {
        GlobalFontSettings.FontResolver ??= new ReportFontResolver();
        return new XFont(FontName, 9);
    });

    public static Task WriteAsync(Stream destination, WeeklyReportPeriod period,
        IAsyncEnumerable<WeeklyReportTaskRow> rows, CancellationToken cancellationToken = default) =>
        WriteAsync(destination, period, rows, null, cancellationToken);

    public static Task WriteAsync(Stream destination, WeeklyReport report, CancellationToken cancellationToken = default) =>
        WriteAsync(destination, report.Period, report.Snapshot.Tasks.ToAsyncEnumerable(), WeeklyReportMetrics.Rows(report), cancellationToken);

    private static async Task WriteAsync(Stream destination, WeeklyReportPeriod period,
        IAsyncEnumerable<WeeklyReportTaskRow> rows, IEnumerable<WeeklyReportMetric>? metrics, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var document = new PdfDocument();
        document.Info.Title = "Báo cáo công việc theo tuần";
        using (var table = new ReportTable(document, period, "Báo cáo công việc theo tuần", TaskColumns))
        {
            var empty = true;
            await foreach (var row in rows.WithCancellation(cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                table.AddRow(row.ToCells(period, "dd/MM/yyyy HH:mm:ss zzz"));
                empty = false;
            }

            if (empty) table.AddEmptyMessage();
        }

        if (metrics is not null)
        {
            using var table = new ReportTable(document, period, "Số liệu báo cáo tuần", MetricColumns);
            foreach (var metric in metrics)
            {
                cancellationToken.ThrowIfCancellationRequested();
                table.AddRow([MetricLabel(metric.Type), metric.Group, metric.Name, metric.Value]);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        using var buffer = new MemoryStream();
        document.Save(buffer, closeStream: false);
        buffer.Position = 0;
        await buffer.CopyToAsync(destination, cancellationToken);
    }

    private static string MetricLabel(string kind) => kind switch
    {
        "period" => "Kỳ báo cáo",
        "totals" => "Tổng hợp",
        "workload" => "Khối lượng",
        _ => "Burndown",
    };

    private sealed class ReportTable : IDisposable
    {
        private readonly PdfDocument _document;
        private readonly WeeklyReportPeriod _period;
        private readonly XFont _headingFont;
        private readonly string _title;
        private readonly (string Heading, double Width)[] _columns;
        private XGraphics? _graphics;
        private double _y;

        internal ReportTable(PdfDocument document, WeeklyReportPeriod period, string title,
            (string Heading, double Width)[] columns)
        {
            _document = document;
            _period = period;
            _title = title;
            _columns = columns;
            _ = BodyFont.Value;
            _headingFont = new XFont(FontName, 16);
            StartPage();
        }

        internal void AddRow(IReadOnlyList<string?> cells)
        {
            var lines = _columns.Select((column, index) => Wrap(cells[index], column.Width - Padding * 2)).ToArray();
            var remaining = lines.Max(column => column.Count);
            const int maxLinesOnPage = (int)((Bottom - 101 - Padding * 2) / LineHeight);
            if (remaining <= maxLinesOnPage && remaining > AvailableLines()) StartPage();

            for (var firstLine = 0; remaining > 0;)
            {
                if (AvailableLines() == 0) StartPage();
                var lineCount = Math.Min(remaining, AvailableLines());
                DrawRow(lines, firstLine, lineCount, header: false);
                firstLine += lineCount;
                remaining -= lineCount;
            }
        }

        internal void AddEmptyMessage() => DrawText("Không có công việc trong khoảng đã chọn.", BodyFont.Value, Left, _y + 10);

        public void Dispose() => _graphics?.Dispose();

        private int AvailableLines() => Math.Max(0, (int)((Bottom - _y - Padding * 2) / LineHeight));

        private void StartPage()
        {
            _graphics?.Dispose();
            var page = _document.AddPage();
            page.Size = PageSize.A4;
            page.Orientation = PageOrientation.Landscape;
            _graphics = XGraphics.FromPdfPage(page);

            var asOf = TimeZoneInfo.ConvertTime(_period.AsOfUtc, _period.TimeZone);
            DrawText(_title, _headingFont, Left, 30);
            DrawText(FormattableString.Invariant($"{_period.Start:dd/MM/yyyy} - {_period.End:dd/MM/yyyy}   |   Múi giờ: {_period.TimeZone.Id}   |   Thống kê lúc {asOf:dd/MM/yyyy HH:mm zzz}"), BodyFont.Value, Left, 53);
            DrawText($"Trang {_document.PageCount}", BodyFont.Value, Left, Bottom + 10);
            _y = 81;
            var headings = _columns.Select(column => Wrap(column.Heading, column.Width - Padding * 2)).ToArray();
            DrawRow(headings, 0, headings.Max(column => column.Count), header: true);
        }

        private void DrawRow(IReadOnlyList<string>[] lines, int firstLine, int lineCount, bool header)
        {
            var x = Left;
            var height = Padding * 2 + lineCount * LineHeight;
            for (var column = 0; column < _columns.Length; column++)
            {
                var width = _columns[column].Width;
                _graphics!.DrawRectangle(XPens.LightGray, header ? XBrushes.AliceBlue : XBrushes.White, x, _y, width, height);
                for (var line = 0; line < lineCount && firstLine + line < lines[column].Count; line++)
                    DrawText(lines[column][firstLine + line], BodyFont.Value, x + Padding, _y + Padding + line * LineHeight);
                x += width;
            }
            _y += height;
        }

        private void DrawText(string value, XFont font, double x, double y) =>
            _graphics!.DrawString(value, font, XBrushes.Black, new XRect(x, y, 0, 0), XStringFormats.TopLeft);

        private IReadOnlyList<string> Wrap(string? value, double width)
        {
            if (string.IsNullOrWhiteSpace(value)) return ["-"];

            var lines = new List<string>();
            var line = new StringBuilder();
            foreach (var word in value.Normalize().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                var candidate = line.Length == 0 ? word : $"{line} {word}";
                if (Fits(candidate, width))
                {
                    line.Clear().Append(candidate);
                    continue;
                }
                if (line.Length > 0) lines.Add(line.ToString());
                line.Clear();

                var elements = StringInfo.GetTextElementEnumerator(word);
                while (elements.MoveNext())
                {
                    var element = elements.GetTextElement();
                    if (line.Length > 0 && !Fits(line + element, width))
                    {
                        lines.Add(line.ToString());
                        line.Clear();
                    }
                    line.Append(element);
                }
            }
            if (line.Length > 0) lines.Add(line.ToString());
            return lines;
        }

        private bool Fits(string text, double width) => _graphics!.MeasureString(text, BodyFont.Value).Width <= width;
    }

    private sealed class ReportFontResolver : IFontResolver
    {
        public FontResolverInfo? ResolveTypeface(string familyName, bool isBold, bool isItalic) =>
            string.Equals(familyName, FontName, StringComparison.OrdinalIgnoreCase) ? new FontResolverInfo(FontName) : null;

        public byte[]? GetFont(string faceName)
        {
            if (faceName != FontName) return null;
            using var stream = typeof(WeeklyReportPdf).Assembly.GetManifestResourceStream("Dashboard.Reports.NotoSans-Regular.ttf")!;
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return buffer.ToArray();
        }
    }
}
