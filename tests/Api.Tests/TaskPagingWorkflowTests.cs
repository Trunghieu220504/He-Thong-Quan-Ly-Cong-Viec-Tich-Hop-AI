using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using TaskManagement.Application.Tasks;
using TaskManagement.Domain.Entities;
using TaskManagement.Domain.Enums;
using TaskManagement.Infrastructure.Persistence;
using static Api.Tests.WorkflowApiFactory;

namespace Api.Tests;

public sealed class TaskPagingWorkflowTests
{
    [Fact]
    public async Task Filters_and_paginates_all_matching_tasks_without_wrapping_large_page_numbers()
    {
        await using var api = new WorkflowApiFactory();
        using var owner = api.CreateClient();
        var actor = await LoginAsync(owner, "task-pages@example.test");
        var project = await CreateAsync(owner, "/api/projects", new { name = "Task paging" });
        var otherProject = await CreateAsync(owner, "/api/projects", new { name = "Other task paging" });
        var due = new DateTime(2026, 12, 21, 17, 0, 0, DateTimeKind.Utc);

        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TaskManagementDbContext>();
            ProjectTask Make(Guid id, string title, DateTime date, string label) =>
                ProjectTask.Create(id, title, null, TaskPriority.High, null, date, actor, labels: [label]).Value!;

            db.Tasks.AddRange(Enumerable.Range(1, 101).Select(i => Make(project, $"Release {i}", due, "ops")));
            db.Tasks.AddRange(
                Make(project, "Release outside window", due.AddDays(1), "ops"),
                Make(project, "Release wrong label", due, "devops"),
                Make(otherProject, "Release other project", due, "ops"));
            await db.SaveChangesAsync();
        }

        var url = $"/api/projects/{project}/tasks?search=release&priority=High&label=ops&dueFrom=2026-12-22T00:00:00%2B07:00&dueTo=2026-12-21T17:00:00Z&pageSize=100";
        var first = (await owner.GetFromJsonAsync<PagedResult<TaskDto>>(url + "&page=1"))!;
        var second = (await owner.GetFromJsonAsync<PagedResult<TaskDto>>(url + "&page=2"))!;
        var pastEnd = (await owner.GetFromJsonAsync<PagedResult<TaskDto>>(url + $"&page={int.MaxValue}"))!;

        Assert.Equal(101, first.TotalCount);
        Assert.Equal(100, first.Items.Count);
        Assert.Equal(101, second.TotalCount);
        Assert.DoesNotContain(Assert.Single(second.Items).Id, first.Items.Select(task => task.Id));
        Assert.Equal(int.MaxValue, pastEnd.Page);
        Assert.Equal(101, pastEnd.TotalCount);
        Assert.Empty(pastEnd.Items);
    }
}
