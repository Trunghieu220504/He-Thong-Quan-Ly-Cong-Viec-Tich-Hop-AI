using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using TaskManagement.Application.Tasks;
using TaskManagement.Contracts;
using static Api.Tests.WorkflowApiFactory;

namespace Api.Tests;

public sealed class ProjectWorkflowTests
{
    [Fact]
    public async Task Project_archive_preserves_members_and_tasks_but_blocks_writes_and_risk()
    {
        await using var api = new WorkflowApiFactory();
        using var owner = api.CreateClient();
        using var outsider = api.CreateClient();
        var ownerId = await LoginAsync(owner, "owner@example.test");
        await LoginAsync(outsider, "outsider@example.test");
        var first = await CreateAsync(owner, "/api/projects", new { name = "First" });
        var second = await CreateAsync(owner, "/api/projects", new { name = "Second" });
        var path = $"/api/projects/{first}";
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PutAsJsonAsync(path,
            new { name = "Planning updates", startDate = "2026-12-20T00:00:00Z", endDate = "2026-12-31T00:00:00Z" })).StatusCode);
        var search = (await owner.GetFromJsonAsync<JsonElement>("/api/projects?search=planning&pageSize=1"));
        Assert.Equal(first, search.GetProperty("items")[0].GetProperty("id").GetGuid());
        Assert.Equal(1, search.GetProperty("totalCount").GetInt32());

        var task = await CreateAsync(owner, path + "/tasks",
            new { title = "Preserved task", priority = "Medium", assigneeId = ownerId, dueDate = DateTime.UtcNow.AddHours(3) });
        var foreign = await CreateAsync(owner, $"/api/projects/{second}/tasks", new { title = "Foreign", priority = "Low" });
        var milestone = new { name = "Launch", dueDate = "2026-12-28T00:00:00Z", status = "Planned", taskIds = new[] { task } };
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync(path + "/milestones", milestone with { taskIds = new[] { foreign } })).StatusCode);
        var milestoneId = await CreateAsync(owner, path + "/milestones", milestone);
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync(path + $"/milestones/{milestoneId}", milestone with { status = "InProgress" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync(path + "/milestones")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.DeleteAsync(path)).StatusCode);

        var sprint = await CreateAsync(owner, path + "/sprints", new { name = "Planned" });
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync($"/api/tasks/{task}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync(path + "/milestones")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.DeleteAsync($"/api/tasks/{task}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.DeleteAsync(path + $"/milestones/{milestoneId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsync($"/api/sprints/{sprint}/start", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.GetAsync(path + "/risks")).StatusCode);
        await using var scope = api.Services.CreateAsyncScope();
        Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<ITaskModuleApi>().QueueDueSoonRemindersAsync(DateTime.UtcNow));
    }

    [Fact]
    public async Task Email_membership_enforces_roles_and_removal_revokes_access()
    {
        await using var api = new WorkflowApiFactory();
        using var owner = api.CreateClient();
        using var admin = api.CreateClient();
        using var member = api.CreateClient();
        using var viewer = api.CreateClient();
        var ownerId = await LoginAsync(owner, "owner@example.test");
        var adminId = await LoginAsync(admin, "admin@example.test");
        var memberId = await LoginAsync(member, "member@example.test");
        var viewerId = await LoginAsync(viewer, "viewer@example.test");
        var id = await CreateAsync(owner, "/api/projects", new { name = "Members" });
        var path = $"/api/projects/{id}";
        var members = path + "/members";

        using var added = await owner.PostAsJsonAsync(members, new { email = " ADMIN@EXAMPLE.TEST ", role = "Admin" });
        Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        Assert.Equal(adminId, (await added.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("userId").GetGuid());
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PostAsJsonAsync(members, new { email = "absent@example.test", role = "Member" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsJsonAsync(members, new { email = "member@example.test", role = "Admin" })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync(members, new { email = "member@example.test", role = "Member" })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync(members, new { userId = viewerId, role = "Viewer" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(members, new { userId = adminId, role = "Member" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PatchAsJsonAsync($"{members}/{adminId}", new { role = "Member" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.DeleteAsync($"{members}/{viewerId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.DeleteAsync($"{members}/{memberId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.DeleteAsync($"{members}/{ownerId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PatchAsJsonAsync($"{members}/{viewerId}", new { role = "Member" })).StatusCode);

        var taskId = await CreateAsync(owner, path + "/tasks", new { title = "Assigned", priority = "Low", assigneeId = memberId });
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"{members}/{memberId}")).StatusCode);
        var task = (await owner.GetFromJsonAsync<TaskDto>($"/api/tasks/{taskId}"))!;
        using var unassign = await owner.PatchAsJsonAsync($"/api/tasks/{taskId}/assignee", new { assigneeId = (Guid?)null, task.Version });
        unassign.EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"{members}/{memberId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync(path + "/tasks")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync(path + "/sprints")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync(path + "/dashboard")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync(path + "/risks")).StatusCode);
    }
}
