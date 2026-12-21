using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using static Api.Tests.WorkflowApiFactory;

namespace Api.Tests;

public sealed class MilestoneRoleWorkflowTests
{
    [Fact]
    public async Task Milestones_enforce_project_roles_and_persist_create_update_delete()
    {
        await using var api = new WorkflowApiFactory();
        using var owner = api.CreateClient();
        using var admin = api.CreateClient();
        using var member = api.CreateClient();
        using var viewer = api.CreateClient();
        using var outsider = api.CreateClient();
        using var anonymous = api.CreateClient();
        await LoginAsync(owner, "milestone-owner@example.test");
        var adminId = await LoginAsync(admin, "milestone-admin@example.test");
        var memberId = await LoginAsync(member, "milestone-member@example.test");
        var viewerId = await LoginAsync(viewer, "milestone-viewer@example.test");
        await LoginAsync(outsider, "milestone-outsider@example.test");
        var project = await CreateAsync(owner, "/api/projects", new { name = "Milestone roles" });
        foreach (var entry in new[] { (adminId, "Admin"), (memberId, "Member"), (viewerId, "Viewer") })
        {
            using var response = await owner.PostAsJsonAsync($"/api/projects/{project}/members", new { userId = entry.Item1, role = entry.Item2 });
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        }
        var url = $"/api/projects/{project}/milestones";
        var input = new { name = "Launch", dueDate = "2026-12-28T00:00:00Z", status = "Planned", taskIds = Array.Empty<Guid>() };
        using var noJwt = await anonymous.GetAsync(url);
        Assert.Equal(HttpStatusCode.Unauthorized, noJwt.StatusCode);
        using var foreignRead = await outsider.GetAsync(url);
        Assert.Equal(HttpStatusCode.Forbidden, foreignRead.StatusCode);
        foreach (var client in new[] { member, viewer, outsider })
        {
            using var denied = await client.PostAsJsonAsync(url, input);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        }
        var milestone = await CreateAsync(owner, url, input);
        var item = $"{url}/{milestone}";
        foreach (var client in new[] { member, viewer })
        {
            using var read = await client.GetAsync(url);
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
            using var deniedUpdate = await client.PutAsJsonAsync(item, input);
            Assert.Equal(HttpStatusCode.Forbidden, deniedUpdate.StatusCode);
            using var deniedDelete = await client.DeleteAsync(item);
            Assert.Equal(HttpStatusCode.Forbidden, deniedDelete.StatusCode);
        }
        using var updated = await admin.PutAsJsonAsync(item, input with { name = "Release", status = "InProgress" });
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var rows = await viewer.GetFromJsonAsync<JsonElement[]>(url);
        var row = Assert.Single(rows!);
        Assert.Equal(milestone, row.GetProperty("id").GetGuid());
        Assert.Equal("Release", row.GetProperty("name").GetString());
        Assert.Equal("InProgress", row.GetProperty("status").GetString());
        using var deleted = await admin.DeleteAsync(item);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Empty((await owner.GetFromJsonAsync<JsonElement[]>(url))!);
    }
}
