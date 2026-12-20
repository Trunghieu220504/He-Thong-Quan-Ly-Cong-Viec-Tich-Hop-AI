using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using TaskManagement.Contracts;
using static Api.Tests.WorkflowApiFactory;

namespace Api.Tests;

public sealed class TaskHistoryWorkflowTests
{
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
