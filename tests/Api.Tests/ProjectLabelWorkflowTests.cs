using System.Net;
using System.Net.Http.Json;
using TaskManagement.Application.Tasks;
using TaskManagement.Application.Tasks.Collaboration;
using TaskManagement.Application.Tasks.Labels;
using static Api.Tests.WorkflowApiFactory;

namespace Api.Tests;

public sealed class ProjectLabelWorkflowTests
{
    [Fact]
    public async Task Catalog_and_assignments_are_scoped_to_project_and_version()
    {
        await using var api = new WorkflowApiFactory();
        using var owner = api.CreateClient();
        using var viewer = api.CreateClient();
        using var outside = api.CreateClient();
        using var anonymous = api.CreateClient();
        var actor = await LoginAsync(owner, "label-owner@example.test");
        var viewerId = await LoginAsync(viewer, "label-viewer@example.test");
        await LoginAsync(outside, "label-outsider@example.test");
        var project = await CreateAsync(owner, "/api/projects", new { name = "Labels" });
        var other = await CreateAsync(owner, "/api/projects", new { name = "Other labels" });
        using var membership = await owner.PostAsJsonAsync($"/api/projects/{project}/members", new { userId = viewerId, role = "Viewer" });
        membership.EnsureSuccessStatusCode();
        var task = await CreateAsync(owner, $"/api/projects/{project}/tasks", new { title = "Task", priority = "Low" });
        var labelUrl = $"/api/projects/{project}/labels";
        using var noJwt = await anonymous.GetAsync(labelUrl);
        Assert.Equal(HttpStatusCode.Unauthorized, noJwt.StatusCode);
        using var forbiddenRead = await outside.GetAsync(labelUrl);
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenRead.StatusCode);
        using var forbiddenCreate = await outside.PostAsJsonAsync(labelUrl, new { name = "Foreign" });
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenCreate.StatusCode);
        var label = await CreateAsync(owner, labelUrl, new { name = " Urgent " });
        var foreign = await CreateAsync(owner, $"/api/projects/{other}/labels", new { name = "Urgent" });
        using var duplicate = await owner.PostAsJsonAsync(labelUrl, new { name = "URGENT" });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal("urgent", Assert.Single((await viewer.GetFromJsonAsync<ProjectLabelDto[]>(labelUrl))!).Name);
        using var denied = await viewer.PostAsJsonAsync(labelUrl, new { name = "Denied" });
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        var taskUrl = $"/api/tasks/{task}";
        using var wrongProject = await owner.PatchAsJsonAsync(taskUrl + $"/labels/{foreign}", new { assigned = true, version = 1 });
        Assert.Equal(HttpStatusCode.NotFound, wrongProject.StatusCode);
        using var assigned = await owner.PatchAsJsonAsync(taskUrl + $"/labels/{label}", new { assigned = true, version = 1 });
        assigned.EnsureSuccessStatusCode();
        var current = (await assigned.Content.ReadFromJsonAsync<TaskDto>())!;
        Assert.Equal(2, current.Version);
        Assert.Equal("urgent", Assert.Single(current.Labels!));
        using var stale = await owner.PatchAsJsonAsync(taskUrl + $"/labels/{label}", new { assigned = false, version = 1 });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

        using var renamed = await owner.PutAsJsonAsync(labelUrl + $"/{label}", new { name = "Release" });
        renamed.EnsureSuccessStatusCode();
        current = (await owner.GetFromJsonAsync<TaskDto>(taskUrl))!;
        Assert.Equal(3, current.Version);
        Assert.Equal("release", Assert.Single(current.Labels!));
        using var removed = await owner.DeleteAsync(labelUrl + $"/{label}");
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        current = (await owner.GetFromJsonAsync<TaskDto>(taskUrl))!;
        Assert.Equal(4, current.Version);
        Assert.Empty(current.Labels!);

        var audit = (await owner.GetFromJsonAsync<TaskAuditDto[]>(taskUrl + "/audit"))!;
        var labelChanges = audit.Where(entry => entry.Action == "task.labels.changed").ToArray();
        Assert.All(labelChanges, entry => Assert.Equal(actor, entry.ActorId));
        Assert.Equal(new (string?, string?)[] { ("release", ""), ("urgent", "release"), ("", "urgent") },
            labelChanges.Select(entry => (entry.BeforeValue, entry.AfterValue)));
    }
}
