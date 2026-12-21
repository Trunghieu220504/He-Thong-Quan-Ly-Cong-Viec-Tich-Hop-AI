using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using TaskManagement.Contracts;
using static Api.Tests.WorkflowApiFactory;

namespace Api.Tests;

public sealed class TaskHistoryWorkflowTests
{
    [Fact]
    public async Task Risk_candidates_page_only_open_tasks_in_active_projects()
    {
        await using var api = new WorkflowApiFactory();
        using var owner = api.CreateClient();
        await LoginAsync(owner, "risk-candidates@example.test");
        var active = await CreateAsync(owner, "/api/projects", new { name = "Active tasks" });
        var archived = await CreateAsync(owner, "/api/projects", new { name = "Archived tasks" });
        var now = DateTime.UtcNow;
        var work = new { title = "Upcoming", priority = "Low", dueDate = now.AddHours(2) };
        var first = await CreateAsync(owner, $"/api/projects/{active}/tasks", work);
        var second = await CreateAsync(owner, $"/api/projects/{active}/tasks", work);
        var deleted = await CreateAsync(owner, $"/api/projects/{active}/tasks", work);
        await CreateAsync(owner, $"/api/projects/{archived}/tasks", work);
        using var deleteTask = await owner.DeleteAsync($"/api/tasks/{deleted}");
        deleteTask.EnsureSuccessStatusCode();
        using var archiveProject = await owner.DeleteAsync($"/api/projects/{archived}");
        archiveProject.EnsureSuccessStatusCode();

        await using var scope = api.Services.CreateAsyncScope();
        var snapshots = scope.ServiceProvider.GetRequiredService<ITaskRiskSnapshotApi>();
        var page1 = Assert.Single(await snapshots.ReadCandidatesAsync(null, now, 1));
        var page2 = Assert.Single(await snapshots.ReadCandidatesAsync(page1.Id, now, 1));
        Assert.Equal(new[] { first, second }.Order(), new[] { page1.Id, page2.Id });
        Assert.Empty(await snapshots.ReadCandidatesAsync(page2.Id, now, 1));
    }

    [Fact]
    public async Task History_keeps_observed_versions_and_ignores_rejected_writes()
    {
        await using var api = new WorkflowApiFactory();
        using var owner = api.CreateClient();
        await LoginAsync(owner, "history@example.test");
        var project = await CreateAsync(owner, "/api/projects", new { name = "History" });
        var from = DateTime.UtcNow.AddMinutes(-1);
        var task = await CreateAsync(owner, $"/api/projects/{project}/tasks", new
        {
            title = "Initial", priority = "Low", estimatedHours = 3
        });
        var url = $"/api/tasks/{task}";
        using var updated = await owner.PutAsJsonAsync(url, new
        {
            title = "Edited", priority = "High", version = 1, estimatedHours = 5, progressPercent = 25
        });
        updated.EnsureSuccessStatusCode();
        using var stale = await owner.PatchAsJsonAsync(url + "/status", new { status = "Done", version = 1 });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

        await using var scope = api.Services.CreateAsyncScope();
        var history = scope.ServiceProvider.GetRequiredService<ITaskHistoryApi>();
        var until = DateTime.UtcNow.AddMinutes(1);
        var first = Assert.Single(await history.ReadProjectHistoryAsync(project, from, until, 0, 1));
        var second = Assert.Single(await history.ReadProjectHistoryAsync(project, from, until, 1, 10));
        Assert.Equal(task, first.TaskId);
        Assert.Equal(1, first.Version);
        Assert.Equal(3d, first.EstimatedHours);
        Assert.Equal(0, first.ProgressPercent);
        Assert.Equal(2, second.Version);
        Assert.Equal(5d, second.EstimatedHours);
        Assert.Equal(25, second.ProgressPercent);
        Assert.Equal(ProjectTaskStatus.Todo, second.Status);
        Assert.Empty(await history.ReadProjectHistoryAsync(Guid.NewGuid(), from, until, 0, 10));
    }
}
