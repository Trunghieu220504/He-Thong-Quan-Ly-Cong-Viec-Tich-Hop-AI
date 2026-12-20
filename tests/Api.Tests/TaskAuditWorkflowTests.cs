using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TaskManagement.Application.Tasks.Collaboration;
using TaskManagement.Contracts.Events;
using TaskManagement.Infrastructure.Persistence;
using static Api.Tests.WorkflowApiFactory;

namespace Api.Tests;

public sealed class TaskAuditWorkflowTests
{
    [Fact]
    public async Task Audit_records_accepted_changes_and_checks_project_access()
    {
        await using var api = new WorkflowApiFactory();
        using var owner = api.CreateClient();
        using var outsider = api.CreateClient();
        var actor = await LoginAsync(owner, "audit-owner@example.test");
        await LoginAsync(outsider, "audit-outsider@example.test");
        var projectId = await CreateAsync(owner, "/api/projects", new { name = "Audit" });
        var taskId = await CreateAsync(owner, $"/api/projects/{projectId}/tasks", new { title = "Initial title", priority = "Low" });
        var url = $"/api/tasks/{taskId}";
        using var edited = await owner.PutAsJsonAsync(url, new { title = "Private content", priority = "High", progressPercent = 50, version = 1 });
        edited.EnsureSuccessStatusCode();
        using var stale = await owner.PatchAsJsonAsync(url + "/status", new { status = "Done", version = 1 });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        using var status = await owner.PatchAsJsonAsync(url + "/status", new { status = "InProgress", version = 2 });
        status.EnsureSuccessStatusCode();
        using var forbidden = await outsider.GetAsync(url + "/audit");
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        var recent = (await owner.GetFromJsonAsync<TaskAuditDto[]>(url + "/audit?pageSize=2"))!;
        Assert.Equal(new[] { "task.status.changed", "task.updated" }, recent.Select(row => row.Action));
        Assert.All(recent, row => Assert.Equal(actor, row.ActorId));
        Assert.Equal("Todo", recent[0].BeforeValue);
        Assert.Equal("InProgress", recent[0].AfterValue);
        Assert.Contains("High", recent[1].AfterValue);
        Assert.DoesNotContain("Private content", recent[1].AfterValue);
        var older = (await owner.GetFromJsonAsync<TaskAuditDto[]>(url + "/audit?page=2&pageSize=2"))!;
        Assert.Equal("task.created", Assert.Single(older).Action);

        using var deleted = await owner.DeleteAsync(url);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TaskManagementDbContext>();
        var deletion = await db.AuditEntries.SingleAsync(a => a.TaskId == taskId && a.Action == "task.deleted");
        Assert.Equal(actor, deletion.ActorId);
        Assert.Equal(1, await db.OutboxMessages.CountAsync(m => m.EventType == typeof(TaskDeletedIntegrationEvent).FullName));
        db.AuditEntries.Remove(await db.AuditEntries.SingleAsync(a => a.Id == older[0].Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
    }
}
