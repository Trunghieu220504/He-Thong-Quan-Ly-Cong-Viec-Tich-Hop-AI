using System.Net;
using System.Net.Http.Json;
using TaskManagement.Application.Tasks;
using static Api.Tests.WorkflowApiFactory;

namespace Api.Tests;

public sealed class TaskVersionWorkflowTests
{
    [Theory]
    [InlineData("status")]
    [InlineData("assignee")]
    [InlineData("update")]
    public async Task Mutations_check_access_then_require_a_positive_current_version(string operation)
    {
        await using var api = new WorkflowApiFactory();
        using var owner = api.CreateClient();
        using var viewer = api.CreateClient();
        using var outside = api.CreateClient();
        using var anonymous = api.CreateClient();
        await LoginAsync(owner, "owner@example.test");
        var viewerId = await LoginAsync(viewer, "viewer@example.test");
        await LoginAsync(outside, "outside@example.test");

        var projectId = await CreateAsync(owner, "/api/projects", new { name = "Version contract" });
        using var membership = await owner.PostAsJsonAsync($"/api/projects/{projectId}/members",
            new { userId = viewerId, role = "Viewer" });
        membership.EnsureSuccessStatusCode();
        var taskId = await CreateAsync(owner, $"/api/projects/{projectId}/tasks",
            new { title = "Original", priority = "Low" });
        var original = (await owner.GetFromJsonAsync<TaskDto>($"/api/tasks/{taskId}"))!;

        using var noJwt = await MutateAsync(anonymous, operation, taskId, null);
        Assert.Equal(HttpStatusCode.Unauthorized, noJwt.StatusCode);
        using var deniedViewer = await MutateAsync(viewer, operation, taskId, null);
        Assert.Equal(HttpStatusCode.Forbidden, deniedViewer.StatusCode);
        using var deniedOutside = await MutateAsync(outside, operation, taskId, null);
        Assert.Equal(HttpStatusCode.Forbidden, deniedOutside.StatusCode);

        foreach (var version in new int?[] { null, 0, -1 })
        {
            using var invalid = await MutateAsync(owner, operation, taskId, version);
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        }
        Assert.Equivalent(original, await owner.GetFromJsonAsync<TaskDto>($"/api/tasks/{taskId}"));

        using var updated = await MutateAsync(owner, operation, taskId, original.Version);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var current = (await updated.Content.ReadFromJsonAsync<TaskDto>())!;
        // Unassigning an already unassigned task is a no-op, so change its title to advance the version.
        if (current.Version == original.Version)
        {
            using var advance = await MutateAsync(owner, "update", taskId, current.Version);
            advance.EnsureSuccessStatusCode();
            current = (await advance.Content.ReadFromJsonAsync<TaskDto>())!;
        }
        Assert.True(current.Version > original.Version);
        using var stale = await MutateAsync(owner, operation, taskId, original.Version);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equivalent(current, await owner.GetFromJsonAsync<TaskDto>($"/api/tasks/{taskId}"));
    }

    private static Task<HttpResponseMessage> MutateAsync(HttpClient client, string operation, Guid taskId, int? version)
    {
        var body = new Dictionary<string, object?>();
        if (version.HasValue) body["version"] = version.Value;
        switch (operation)
        {
            case "status":
                body["status"] = "InProgress";
                return client.PatchAsJsonAsync($"/api/tasks/{taskId}/status", body);
            case "assignee":
                body["assigneeId"] = null;
                return client.PatchAsJsonAsync($"/api/tasks/{taskId}/assignee", body);
            default:
                body["title"] = "Updated";
                body["priority"] = "High";
                body["progressPercent"] = 50;
                return client.PutAsJsonAsync($"/api/tasks/{taskId}", body);
        }
    }
}
