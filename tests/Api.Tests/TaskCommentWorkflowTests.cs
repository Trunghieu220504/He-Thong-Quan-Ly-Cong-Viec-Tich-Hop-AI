using System.Net;
using System.Net.Http.Json;
using TaskManagement.Application.Tasks.Collaboration;
using static Api.Tests.WorkflowApiFactory;

namespace Api.Tests;

public sealed class TaskCommentWorkflowTests
{
    [Fact]
    public async Task Comments_enforce_authorship_membership_and_persist_edits_and_deletion()
    {
        await using var api = new WorkflowApiFactory();
        using var owner = api.CreateClient();
        using var author = api.CreateClient();
        using var member = api.CreateClient();
        using var viewer = api.CreateClient();
        using var outsider = api.CreateClient();
        using var anonymous = api.CreateClient();
        await LoginAsync(owner, "comment-owner@example.test");
        var authorId = await LoginAsync(author, "comment-author@example.test");
        var memberId = await LoginAsync(member, "comment-member@example.test");
        var viewerId = await LoginAsync(viewer, "comment-viewer@example.test");
        await LoginAsync(outsider, "comment-outsider@example.test");
        var project = await CreateAsync(owner, "/api/projects", new { name = "Private comments" });
        foreach (var entry in new[] { (authorId, "Member"), (memberId, "Member"), (viewerId, "Viewer") })
        {
            using var response = await owner.PostAsJsonAsync($"/api/projects/{project}/members", new { userId = entry.Item1, role = entry.Item2 });
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        }
        var task = await CreateAsync(owner, $"/api/projects/{project}/tasks", new { title = "Comments", priority = "Low" });
        var url = $"/api/tasks/{task}/comments";
        using var noJwt = await anonymous.GetAsync(url);
        Assert.Equal(HttpStatusCode.Unauthorized, noJwt.StatusCode);
        using var deniedRead = await outsider.GetAsync(url);
        Assert.Equal(HttpStatusCode.Forbidden, deniedRead.StatusCode);
        foreach (var client in new[] { viewer, outsider })
        {
            using var denied = await client.PostAsJsonAsync(url, new { body = "Forbidden" });
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        }
        var comment = await CreateAsync(author, url, new { body = "Original private comment" });
        var itemUrl = $"/api/comments/{comment}";
        foreach (var client in new[] { member, viewer, outsider })
        {
            using var denied = await client.PutAsJsonAsync(itemUrl, new { body = "Unauthorized edit" });
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        }
        using var edited = await author.PutAsJsonAsync(itemUrl, new { body = "Updated comment" });
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        var page = await viewer.GetFromJsonAsync<TaskCommentPage>(url + "?pageSize=1");
        var row = Assert.Single(page!.Items);
        Assert.Equal(comment, row.Id);
        Assert.Equal(authorId, row.AuthorId);
        Assert.Equal("Updated comment", row.Body);
        using var deniedDelete = await member.DeleteAsync(itemUrl);
        Assert.Equal(HttpStatusCode.Forbidden, deniedDelete.StatusCode);
        using var deleted = await author.DeleteAsync(itemUrl);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Empty((await owner.GetFromJsonAsync<TaskCommentPage>(url))!.Items);
        using var missing = await author.PutAsJsonAsync(itemUrl, new { body = "Cannot restore" });
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }
}
