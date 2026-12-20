using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Sprints.Contracts;
using TaskManagement.Application.Tasks;
using static Api.Tests.WorkflowApiFactory;

namespace Api.Tests;

public sealed class SprintHierarchyIntegrationTests
{
    [Fact]
    public async Task Workload_reads_persisted_hierarchy_and_restores_parent_hours_after_leaf_deletion()
    {
        await using var api = new WorkflowApiFactory();
        using var owner = api.CreateClient();
        var assigneeId = await LoginAsync(owner, "sprint-hierarchy@example.test");
        var projectId = await CreateAsync(owner, "/api/projects", new { name = "Sprint workload" });
        var tasks = $"/api/projects/{projectId}/tasks";
        var sprintId = await CreateAsync(owner, $"/api/projects/{projectId}/sprints", new { name = "Sprint" });
        var sprint = $"/api/sprints/{sprintId}";

        var root = await CreateAsync(owner, tasks, new { title = "Root", priority = "Low", assigneeId, estimatedHours = 20 });
        var middle = await CreateAsync(owner, tasks, new { title = "Intermediate", priority = "Low", assigneeId, estimatedHours = 12 });
        var leaf = await CreateAsync(owner, tasks, new { title = "Leaf", priority = "Low", assigneeId, estimatedHours = 8, progressPercent = 25 });
        var otherRoot = await CreateAsync(owner, tasks, new { title = "Other root", priority = "Low", assigneeId, estimatedHours = 10, progressPercent = 10 });
        var outside = await CreateAsync(owner, tasks, new { title = "Outside sprint", priority = "Low", assigneeId, estimatedHours = 40 });

        await SetParentAsync(owner, middle, root);
        await SetParentAsync(owner, leaf, middle);
        await SetParentAsync(owner, outside, otherRoot);
        foreach (var taskId in new[] { root, leaf, otherRoot })
        {
            using var response = await owner.PostAsJsonAsync($"{sprint}/tasks", new { taskId });
            response.EnsureSuccessStatusCode();
        }

        var workload = (await owner.GetFromJsonAsync<SprintWorkloadReport>($"{sprint}/workload"))!;
        var row = Assert.Single(workload.Assignees);
        Assert.Equal(assigneeId, row.AssigneeId);
        Assert.Equal(3, row.RemainingTasks);
        Assert.Equal(15d, row.RemainingHours);

        using var deletion = await owner.DeleteAsync($"/api/tasks/{leaf}");
        deletion.EnsureSuccessStatusCode();
        var afterDeletion = Assert.Single((await owner.GetFromJsonAsync<SprintWorkloadReport>($"{sprint}/workload"))!.Assignees);
        Assert.Equal(2, afterDeletion.RemainingTasks);
        Assert.Equal(29d, afterDeletion.RemainingHours);

        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
        var report = (await owner.GetFromJsonAsync<SprintProgressReport>($"{sprint}/burndown/history", json))!;
        Assert.Contains(report.ScopeChanges, change => change.TaskId == leaf && change.Reason == SprintProgressReason.TaskDeleted);
    }

    private static async Task SetParentAsync(HttpClient client, Guid taskId, Guid parentTaskId)
    {
        var path = $"/api/tasks/{taskId}";
        var current = (await client.GetFromJsonAsync<TaskDto>(path))!;
        using var response = await client.PatchAsJsonAsync($"{path}/parent", new { parentTaskId, version = current.Version });
        response.EnsureSuccessStatusCode();
    }
}
