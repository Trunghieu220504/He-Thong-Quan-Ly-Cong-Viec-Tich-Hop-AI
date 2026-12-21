using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Sprints.Contracts;
using TaskManagement.Application.Tasks;
using static Api.Tests.WorkflowApiFactory;

namespace Api.Tests;

public sealed class SprintProgressWorkflowTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    [Fact]
    public async Task Records_actual_scope_and_completion_across_local_midnight()
    {
        var clock = new TestClock(new DateTimeOffset(2026, 12, 20, 16, 58, 0, TimeSpan.Zero));
        await using var api = new ClockedWorkflowApi(clock);
        using var owner = api.CreateClient();
        using var outsider = api.CreateClient();
        var ownerId = await LoginAsync(owner, "sprint-owner@example.test");
        await LoginAsync(outsider, "sprint-outsider@example.test");
        var projectId = await CreateAsync(owner, "/api/projects", new { name = "Reporting" });
        var sprintId = await CreateAsync(owner, $"/api/projects/{projectId}/sprints", new { name = "Sprint 6" });
        var sprint = $"/api/sprints/{sprintId}";
        var history = $"{sprint}/burndown/history";
        var taskPath = $"/api/projects/{projectId}/tasks";
        var estimated = await CreateAsync(owner, taskPath, new
        {
            title = "Estimated",
            priority = "Low",
            assigneeId = ownerId,
            estimatedHours = 8,
            progressPercent = 25
        });
        var unknown = await CreateAsync(owner, taskPath, new { title = "Unknown", priority = "Low" });
        var empty = await owner.GetFromJsonAsync<SprintProgressReport>(history, JsonOptions);
        Assert.Empty(empty!.Points);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync(history)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync($"{sprint}/workload")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.GetAsync($"{history}?timeZone=Invalid/Zone")).StatusCode);

        await AttachAsync(owner, sprint, estimated);
        clock.Advance(TimeSpan.FromMinutes(1));
        await AttachAsync(owner, sprint, unknown);
        var before = await owner.GetFromJsonAsync<SprintWorkloadReport>($"{sprint}/workload");
        Assert.Contains(before!.Assignees, row => row.AssigneeId == ownerId && row.RemainingHours == 6);
        Assert.Contains(before.Assignees, row => row.AssigneeId == null
            && row.RemainingHours == null && row.WorkItemsWithUnknownHours == 1);

        clock.Advance(TimeSpan.FromMinutes(2));
        (await owner.PostAsync($"{sprint}/start", null)).EnsureSuccessStatusCode();
        (await owner.DeleteAsync($"{sprint}/tasks/{unknown}")).EnsureSuccessStatusCode();
        clock.Advance(TimeSpan.FromMinutes(1));
        await AttachAsync(owner, sprint, unknown);
        clock.Advance(TimeSpan.FromMinutes(1));
        var current = await owner.GetFromJsonAsync<TaskDto>($"/api/tasks/{estimated}");
        (await owner.PatchAsJsonAsync($"/api/tasks/{estimated}/status",
            new { status = "Done", version = current!.Version })).EnsureSuccessStatusCode();
        clock.Advance(TimeSpan.FromMinutes(1));
        (await owner.DeleteAsync($"/api/tasks/{unknown}")).EnsureSuccessStatusCode();
        clock.Advance(TimeSpan.FromMinutes(1));
        (await owner.PostAsync($"{sprint}/complete", null)).EnsureSuccessStatusCode();

        var report = (await owner.GetFromJsonAsync<SprintProgressReport>(history, JsonOptions))!;
        Assert.Collection(report.Points,
            point => Assert.Equal((new DateOnly(2026, 12, 20), 2, 0, 2), (point.Date, point.Total, point.Completed, point.Remaining)),
            point => Assert.Equal((new DateOnly(2026, 12, 21), 1, 1, 0), (point.Date, point.Total, point.Completed, point.Remaining)));
        Assert.Equal(new[]
        {
            SprintProgressReason.TaskAdded, SprintProgressReason.TaskAdded, SprintProgressReason.TaskRemoved,
            SprintProgressReason.TaskAdded, SprintProgressReason.TaskDeleted
        }, report.ScopeChanges.Select(change => change.Reason));
        var utcReport = (await owner.GetFromJsonAsync<SprintProgressReport>($"{history}?timeZone=UTC", JsonOptions))!;
        Assert.Equal(new DateOnly(2026, 12, 20), Assert.Single(utcReport.Points).Date);
        var beforeMidnight = new DateTimeOffset(2026, 12, 20, 23, 59, 0, TimeSpan.FromHours(7));
        var cutoff = Uri.EscapeDataString(beforeMidnight.ToString("O"));
        var historical = (await owner.GetFromJsonAsync<SprintProgressReport>($"{history}?asOf={cutoff}", JsonOptions))!;
        Assert.Equal(beforeMidnight.UtcDateTime, historical.AsOfUtc);
        Assert.Equal(2, Assert.Single(historical.Points).Remaining);
        Assert.Equal(2, historical.ScopeChanges.Count);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.GetAsync($"{history}?asOf=2026-12-21T00:00:00Z")).StatusCode);

        var after = await owner.GetFromJsonAsync<SprintWorkloadReport>($"{sprint}/workload");
        var final = Assert.Single(after!.Assignees);
        Assert.Equal(0, final.RemainingTasks);
        Assert.Equal(0d, final.RemainingHours);
    }

    [Fact]
    public async Task Workload_counts_child_estimates_once_and_excludes_deleted_work()
    {
        await using var api = new WorkflowApiFactory();
        using var owner = api.CreateClient();
        var actor = await LoginAsync(owner, "workload-tree@example.test");
        var project = await CreateAsync(owner, "/api/projects", new { name = "Workload tree" });
        var taskPath = $"/api/projects/{project}/tasks";
        var sprintId = await CreateAsync(owner, $"/api/projects/{project}/sprints", new { name = "Sprint 6" });
        var sprint = $"/api/sprints/{sprintId}";
        var parent = await CreateAsync(owner, taskPath,
            new { title = "Parent", priority = "Low", assigneeId = actor, estimatedHours = 10 });
        var child = await CreateAsync(owner, taskPath,
            new { title = "Child", priority = "Low", assigneeId = actor, estimatedHours = 4, progressPercent = 25 });
        using var linked = await owner.PatchAsJsonAsync($"/api/tasks/{child}/parent", new { parentTaskId = parent, version = 1 });
        linked.EnsureSuccessStatusCode();
        await AttachAsync(owner, sprint, parent);
        await AttachAsync(owner, sprint, child);

        var before = await owner.GetFromJsonAsync<SprintWorkloadReport>($"{sprint}/workload");
        var workload = Assert.Single(before!.Assignees);
        Assert.Equal(2, workload.RemainingTasks);
        Assert.Equal(3d, workload.RemainingHours);
        using var deleted = await owner.DeleteAsync($"/api/tasks/{child}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        var after = await owner.GetFromJsonAsync<SprintWorkloadReport>($"{sprint}/workload");
        workload = Assert.Single(after!.Assignees);
        Assert.Equal(1, workload.RemainingTasks);
        Assert.Equal(10d, workload.RemainingHours);
    }

    private static async Task AttachAsync(HttpClient client, string sprint, Guid taskId)
    {
        using var response = await client.PostAsJsonAsync($"{sprint}/tasks", new { taskId });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan elapsed) => now += elapsed;
    }

    private sealed class ClockedWorkflowApi(TestClock clock) : WorkflowApiFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureServices(services => services.AddSingleton<TimeProvider>(clock));
        }
    }
}
