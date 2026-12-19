using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Dashboard.Application.Reports;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using PdfSharp.Pdf.IO;
using SharedKernel;
using static Api.Tests.WorkflowApiFactory;

namespace Api.Tests;

public sealed class WeeklyReportWorkflowTests
{
    private const string Filters = "?start=2025-12-13&end=2025-12-19&timeZone=Asia%2FHo_Chi_Minh&asOf=2025-12-19T09%3A00%3A00%2B07%3A00";

    [Fact]
    public async Task ProductionHostReportsHistoricalSourceUnavailableWithoutExportingPlaceholderData()
    {
        await using var api = new WorkflowApiFactory();
        using var owner = api.CreateClient();
        await LoginAsync(owner, "no-report-source@example.test");
        var projectId = await CreateAsync(owner, "/api/projects", new { name = "No history adapter" });

        foreach (var format in new[] { "json", "csv", "pdf" })
        {
            using var response = await owner.GetAsync($"{PathFor(projectId)}&format={format}");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Null(response.Content.Headers.ContentDisposition);
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("Nguồn lịch sử báo cáo chưa sẵn sàng.", problem.GetProperty("detail").GetString());
        }
    }

    [Fact]
    public async Task RejectsOutsidersInvalidFiltersAndArchivedProjectsBeforeExport()
    {
        var source = new ReportSource();
        await using var host = new ReportApiFactory(source);
        using var outsider = host.CreateClient();
        using var anonymous = host.CreateClient();
        using var owner = host.CreateClient();
        await LoginAsync(outsider, "report-outsider@example.test");
        await LoginAsync(owner, "report-owner@example.test");
        var projectId = await CreateAsync(owner, "/api/projects", new { name = "Private report" });

        foreach (var format in new[] { "json", "csv", "pdf" })
        {
            await AssertStatusAsync(anonymous, $"{PathFor(projectId)}&format={format}", HttpStatusCode.Unauthorized);
            await AssertStatusAsync(outsider, $"{PathFor(projectId)}&format={format}", HttpStatusCode.Forbidden);
        }
        await AssertStatusAsync(owner, PathFor(Guid.NewGuid()), HttpStatusCode.NotFound);
        await AssertStatusAsync(owner, PathFor(projectId).Replace("Asia%2FHo_Chi_Minh", "Invalid%2FZone"), HttpStatusCode.BadRequest);
        await AssertStatusAsync(owner, PathFor(projectId).Replace("%2B07%3A00", string.Empty), HttpStatusCode.BadRequest);
        await AssertStatusAsync(owner, $"{PathFor(projectId)}&format=xlsx", HttpStatusCode.BadRequest);
        Assert.Empty(source.Calls);

        source.ArchivedProject = projectId;
        await AssertStatusAsync(owner, $"{PathFor(projectId)}&format=pdf", HttpStatusCode.NotFound);
        Assert.Single(source.Calls);
    }

    [Fact]
    public async Task ViewerGetsTheSameReportedTaskRowsInJsonCsvAndPdf()
    {
        var source = new ReportSource();
        await using var host = new ReportApiFactory(source);
        using var owner = host.CreateClient();
        using var viewer = host.CreateClient();
        await LoginAsync(owner, "report-export-owner@example.test");
        var viewerId = await LoginAsync(viewer, "report-export-viewer@example.test");
        var projectId = await CreateAsync(owner, "/api/projects", new { name = "Weekly CSV and PDF" });
        using var membership = await owner.PostAsJsonAsync($"/api/projects/{projectId}/members",
            new { userId = viewerId, role = "Viewer" });
        Assert.Equal(HttpStatusCode.Created, membership.StatusCode);

        using var json = await viewer.GetAsync(PathFor(projectId));
        json.EnsureSuccessStatusCode();
        Assert.True(json.Headers.CacheControl?.NoStore);
        var body = await json.Content.ReadFromJsonAsync<JsonElement>();
        var snapshot = body.GetProperty("snapshot");
        var rows = snapshot.GetProperty("tasks").Deserialize<WeeklyReportTaskRow[]>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Equal(source.Tasks, rows);
        Assert.Equal(JsonValueKind.Null, snapshot.GetProperty("burndown").ValueKind);
        Assert.Equal(JsonValueKind.Null, snapshot.GetProperty("historyAvailableFromUtc").ValueKind);

        using var csv = await viewer.GetAsync($"{PathFor(projectId)}&format=csv");
        csv.EnsureSuccessStatusCode();
        Assert.Equal("text/csv", csv.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", csv.Content.Headers.ContentDisposition?.DispositionType);
        var csvText = Encoding.UTF8.GetString(await csv.Content.ReadAsByteArrayAsync());
        Assert.Equal(source.Tasks.Count + 1, csvText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.Contains(source.Tasks[^1].Id.ToString(), csvText, StringComparison.Ordinal);

        using var pdf = await viewer.GetAsync($"{PathFor(projectId)}&format=pdf");
        pdf.EnsureSuccessStatusCode();
        Assert.Equal("application/pdf", pdf.Content.Headers.ContentType?.MediaType);
        using var pdfStream = new MemoryStream(await pdf.Content.ReadAsByteArrayAsync());
        using var document = PdfReader.Open(pdfStream, PdfDocumentOpenMode.Import);
        Assert.True(document.PageCount > 1);

        Assert.Equal(3, source.Calls.Count);
        Assert.All(source.Calls, call =>
        {
            Assert.Equal(projectId, call.ProjectId);
            Assert.Equal(new DateTimeOffset(2025, 12, 12, 17, 0, 0, TimeSpan.Zero), call.Period.FromUtc);
            Assert.Equal(new DateTimeOffset(2025, 12, 19, 17, 0, 0, TimeSpan.Zero), call.Period.ToUtcExclusive);
            Assert.Equal(new DateTimeOffset(2025, 12, 19, 2, 0, 0, TimeSpan.Zero), call.Period.AsOfUtc);
        });
    }

    private static string PathFor(Guid projectId) => $"/api/projects/{projectId}/reports/weekly{Filters}";

    private static async Task AssertStatusAsync(HttpClient client, string path, HttpStatusCode expected)
    {
        using var response = await client.GetAsync(path);
        Assert.Equal(expected, response.StatusCode);
        Assert.Null(response.Content.Headers.ContentDisposition);
    }

    private sealed class ReportApiFactory(IWeeklyReportSource source) : WorkflowApiFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureServices(services => services.AddSingleton(source));
        }
    }

    private sealed class ReportSource : IWeeklyReportSource
    {
        public List<(Guid ProjectId, WeeklyReportPeriod Period)> Calls { get; } = [];
        public Guid? ArchivedProject { get; set; }
        public IReadOnlyList<WeeklyReportTaskRow> Tasks { get; } = Enumerable.Range(1, 125)
            .Select(n => new WeeklyReportTaskRow(Guid.NewGuid(), null, $"Công việc {n}", "Người thực hiện",
                "Todo", null, n % 2 == 0 ? 2.5 : null, 25, null)).ToArray();

        public Task<Result<WeeklyReportSnapshot>> ReadAsync(Guid projectId, WeeklyReportPeriod period,
            CancellationToken cancellationToken)
        {
            Calls.Add((projectId, period));
            return Task.FromResult(projectId == ArchivedProject
                ? Result<WeeklyReportSnapshot>.NotFound("Dự án không còn hoạt động.")
                : Result<WeeklyReportSnapshot>.Success(new(Tasks, new(Tasks.Count, 0, 0, 0, null, null, null), null, null, null)));
        }
    }
}
