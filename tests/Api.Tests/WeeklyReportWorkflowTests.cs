using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Dashboard.Application.Reports;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PdfSharp.Pdf.IO;
using RiskAI.Domain;
using RiskAI.Infrastructure.Persistence;
using SharedKernel;
using static Api.Tests.WorkflowApiFactory;

namespace Api.Tests;

public sealed class WeeklyReportWorkflowTests
{
    private const string Filters = "?start=2025-12-13&end=2025-12-19&timeZone=Asia%2FHo_Chi_Minh&asOf=2025-12-19T09%3A00%3A00%2B07%3A00";

    [Fact]
    public async Task HostWithoutHistoricalSourceDoesNotExportPlaceholderData()
    {
        await using var api = new ReportApiFactory(null);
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
        Assert.Equal(source.Tasks.Count, csvText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries)
            .Count(line => line.EndsWith(",task,,,", StringComparison.Ordinal)));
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

    [Fact]
    public async Task ProductionReportReadsRealHistoryAcrossPagesWithoutUsingLaterVersions()
    {
        await using var api = new WorkflowApiFactory();
        using var owner = api.CreateClient();
        await LoginAsync(owner, "live-weekly-report@example.test");
        var project = await CreateAsync(owner, "/api/projects", new { name = "Live weekly report" });
        var prefix = $"/api/projects/{project}";
        var parent = await CreateAsync(owner, prefix + "/tasks", new { title = "Parent estimate", priority = "Low", estimatedHours = 100 });
        var leaf = await CreateAsync(owner, prefix + "/tasks", new { title = "Historical title", priority = "Low", estimatedHours = 8, progressPercent = 25 });
        using var hierarchy = await owner.PatchAsJsonAsync($"/api/tasks/{leaf}/parent", new { parentTaskId = parent, version = 1 });
        hierarchy.EnsureSuccessStatusCode();
        for (var index = 0; index < 103; index++)
            await CreateAsync(owner, prefix + "/tasks", new { title = $"Work {index}", priority = "Low" });

        var otherProject = await CreateAsync(owner, "/api/projects", new { name = "Other project" });
        var excluded = await CreateAsync(owner, $"/api/projects/{otherProject}/tasks", new { title = "Private", priority = "Low" });
        var sprint = await CreateAsync(owner, prefix + "/sprints", new { name = "Sprint weekly" });
        using var attach = await owner.PostAsJsonAsync($"/api/sprints/{sprint}/tasks", new { taskId = leaf });
        attach.EnsureSuccessStatusCode();
        using var started = await owner.PostAsync($"/api/sprints/{sprint}/start", null);
        started.EnsureSuccessStatusCode();

        var assessedAt = DateTimeOffset.UtcNow;
        await api.Services.GetRequiredService<TaskRiskStore>().SaveAsync(new RiskAssessment(leaf, project, 2,
            assessedAt.AddDays(1), null, assessedAt, RiskLevel.High, "test-approved"), TimeSpan.Zero);
        var asOf = DateTimeOffset.UtcNow;
        using var edit = await owner.PutAsJsonAsync($"/api/tasks/{leaf}", new
        {
            title = "New title", priority = "Low", estimatedHours = 80, progressPercent = 99, version = 2,
        });
        edit.EnsureSuccessStatusCode();
        using var delete = await owner.DeleteAsync($"/api/tasks/{leaf}");
        delete.EnsureSuccessStatusCode();

        var localDate = TimeZoneInfo.ConvertTime(asOf, TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh"));
        var url = FormattableString.Invariant($"{prefix}/reports/weekly?start={localDate.AddDays(-1):yyyy-MM-dd}&end={localDate:yyyy-MM-dd}&timeZone=Asia%2FHo_Chi_Minh");
        var oldUrl = url + "&asOf=" + Uri.EscapeDataString(asOf.ToString("O"));
        var before = await ReadSnapshotAsync(owner, oldUrl);
        Assert.Equal(105, before.Tasks.Count);
        Assert.DoesNotContain(before.Tasks, row => row.Id == excluded);
        var observed = Assert.Single(before.Tasks, row => row.Id == leaf);
        Assert.Equal("Historical title", observed.Title);
        Assert.Equal(parent, observed.ParentId);
        Assert.Equal(8, observed.EstimatedHours);
        Assert.Equal("high", observed.Risk);
        Assert.Equal(104, before.Totals!.ParentTasks);
        Assert.Equal(1, before.Totals.Subtasks);
        Assert.Equal(1, before.Totals.HighRisk);
        Assert.Equal(104, before.Totals.TasksWithoutRisk);
        Assert.Equal(6, Assert.Single(before.Workload!).RemainingHours);
        Assert.Equal(103, Assert.Single(before.Workload!).WorkItemsWithUnknownHours);
        Assert.Equal(1, Assert.Single(before.Burndown!, day => day.SprintId == sprint).InScope);

        var after = await ReadSnapshotAsync(owner, url);
        Assert.Equal(104, after.Tasks.Count);
        Assert.DoesNotContain(after.Tasks, row => row.Id == leaf);
        Assert.Equal(100, Assert.Single(after.Workload!).RemainingHours);
        using var csv = await owner.GetAsync(oldUrl + "&format=csv");
        csv.EnsureSuccessStatusCode();
        var csvText = await csv.Content.ReadAsStringAsync();
        Assert.Contains("Historical title", csvText);
        Assert.DoesNotContain("\"New title\"", csvText);
        Assert.Contains("workload,\"Chưa giao\",\"Giờ còn lại đã biết\",\"6\"", csvText);
        Assert.Contains("burndown,\"Sprint weekly", csvText);

        var noHistory = await ReadSnapshotAsync(owner, $"{prefix}/reports/weekly?start=2024-01-01&end=2024-01-07&timeZone=UTC");
        Assert.Empty(noHistory.Tasks);
        Assert.Null(noHistory.Totals);
        Assert.Null(noHistory.Burndown);
        Assert.Null(noHistory.HistoryAvailableFromUtc);

        using var archive = await owner.DeleteAsync(prefix);
        archive.EnsureSuccessStatusCode();
        await AssertStatusAsync(owner, url + "&format=pdf", HttpStatusCode.NotFound);
    }

    private static async Task<WeeklyReportSnapshot> ReadSnapshotAsync(HttpClient client, string url)
    {
        var response = await client.GetFromJsonAsync<JsonElement>(url);
        return response.GetProperty("snapshot").Deserialize<WeeklyReportSnapshot>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    }

    private static async Task AssertStatusAsync(HttpClient client, string path, HttpStatusCode expected)
    {
        using var response = await client.GetAsync(path);
        Assert.Equal(expected, response.StatusCode);
        Assert.Null(response.Content.Headers.ContentDisposition);
    }

    private sealed class ReportApiFactory(IWeeklyReportSource? source) : WorkflowApiFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IWeeklyReportSource>();
                if (source is not null) services.AddSingleton(source);
            });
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
