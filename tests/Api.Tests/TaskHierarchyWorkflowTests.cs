using System.Net;
using System.Net.Http.Json;
using TaskManagement.Application.Tasks;
using static Api.Tests.WorkflowApiFactory;

namespace Api.Tests;

public sealed class TaskHierarchyWorkflowTests
{
    [Fact]
    public async Task Task_hierarchy_rejects_cycles_and_requires_children_to_finish_first()
    {
        await using var api = new WorkflowApiFactory();
        using var owner = api.CreateClient();
        using var viewer = api.CreateClient();
        await LoginAsync(owner, "hierarchy-owner@example.test");
        var viewerId = await LoginAsync(viewer, "hierarchy-viewer@example.test");
        var project = await CreateAsync(owner, "/api/projects", new { name = "Hierarchy" });
        var otherProject = await CreateAsync(owner, "/api/projects", new { name = "Other project" });
        var root = await CreateAsync(owner, $"/api/projects/{project}/tasks", new { title = "Root", priority = "Low" });
        var child = await CreateAsync(owner, $"/api/projects/{project}/tasks", new { title = "Child", priority = "Low" });
        var other = await CreateAsync(owner, $"/api/projects/{otherProject}/tasks", new { title = "Other", priority = "Low" });
        using var membership = await owner.PostAsJsonAsync($"/api/projects/{project}/members", new { userId = viewerId, role = "Viewer" });
        membership.EnsureSuccessStatusCode();

        using var denied = await LinkAsync(viewer, child, root, 1);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using var differentProject = await LinkAsync(owner, child, other, 1);
        Assert.Equal(HttpStatusCode.BadRequest, differentProject.StatusCode);
        using var linked = await LinkAsync(owner, child, root, 1);
        linked.EnsureSuccessStatusCode();
        var linkedChild = (await linked.Content.ReadFromJsonAsync<TaskDto>())!;
        Assert.Equal(root, linkedChild.ParentTaskId);
        Assert.Equal(root, (await owner.GetFromJsonAsync<TaskDto>($"/api/tasks/{child}"))!.ParentTaskId);
        using var stale = await LinkAsync(owner, child, null, 1);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

        var parent = (await owner.GetFromJsonAsync<TaskDto>($"/api/tasks/{root}"))!;
        using var cycle = await LinkAsync(owner, root, child, parent.Version);
        Assert.Equal(HttpStatusCode.BadRequest, cycle.StatusCode);
        using var parentDeletion = await owner.DeleteAsync($"/api/tasks/{root}");
        Assert.Equal(HttpStatusCode.Conflict, parentDeletion.StatusCode);
        using var earlyCompletion = await SetStatusAsync(owner, root, "Done", parent.Version);
        Assert.Equal(HttpStatusCode.Conflict, earlyCompletion.StatusCode);

        using var childDone = await SetStatusAsync(owner, child, "Done", linkedChild.Version);
        childDone.EnsureSuccessStatusCode();
        using var parentDone = await SetStatusAsync(owner, root, "Done", parent.Version);
        parentDone.EnsureSuccessStatusCode();
        var doneChild = (await childDone.Content.ReadFromJsonAsync<TaskDto>())!;
        using var reopen = await SetStatusAsync(owner, child, "Todo", doneChild.Version);
        Assert.Equal(HttpStatusCode.Conflict, reopen.StatusCode);
        using var detached = await LinkAsync(owner, child, null, doneChild.Version);
        detached.EnsureSuccessStatusCode();
        Assert.Null((await detached.Content.ReadFromJsonAsync<TaskDto>())!.ParentTaskId);
    }

    private static Task<HttpResponseMessage> LinkAsync(HttpClient client, Guid task, Guid? parentTaskId, int version) =>
        client.PatchAsJsonAsync($"/api/tasks/{task}/parent", new { parentTaskId, version });

    private static Task<HttpResponseMessage> SetStatusAsync(HttpClient client, Guid task, string status, int version) =>
        client.PatchAsJsonAsync($"/api/tasks/{task}/status", new { status, version });
}
