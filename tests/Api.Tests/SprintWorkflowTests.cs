using System.Net;
using System.Net.Http.Json;
using Sprints.Application.Sprints;
using static Api.Tests.WorkflowApiFactory;

namespace Api.Tests;

public sealed class SprintWorkflowTests
{
    [Fact]
    public async Task Owner_can_detach_from_open_sprints_and_burndown_excludes_detached_or_deleted_tasks()
    {
        await using var api = new WorkflowApiFactory();
        using var owner = api.CreateClient();
        using var member = api.CreateClient();
        using var anonymous = api.CreateClient();
        await LoginAsync(owner, "owner@example.test");
        var memberId = await LoginAsync(member, "member@example.test");

        var projectId = await CreateAsync(owner, "/api/projects", new { name = "Workflow" });
        using var membership = await owner.PostAsJsonAsync($"/api/projects/{projectId}/members",
            new { userId = memberId, role = "Member" });
        membership.EnsureSuccessStatusCode();
        var sprintPath = $"/api/projects/{projectId}/sprints";
        var sprintId = await CreateAsync(owner, sprintPath,
            new { name = "Sprint", startDate = "2026-12-07T08:00:00", endDate = "2026-12-14T08:00:00" });
        var sprint = Assert.Single((await owner.GetFromJsonAsync<SprintDates[]>(sprintPath))!);
        Assert.Equal(new DateTime(2026, 12, 7, 8, 0, 0), sprint.StartDate);
        Assert.Equal(new DateTime(2026, 12, 14, 8, 0, 0), sprint.EndDate);
        if (api.UsesPostgres)
        {
            Assert.Equal(DateTimeKind.Utc, sprint.StartDate.Kind);
            Assert.Equal(DateTimeKind.Utc, sprint.EndDate.Kind);
        }

        var taskPath = $"/api/projects/{projectId}/tasks";
        var taskId = await CreateAsync(owner, taskPath, new { title = "Detach from planning", priority = "Low" });
        var deletedId = await CreateAsync(owner, taskPath, new { title = "Already deleted", priority = "Low" });
        var sprintBase = $"/api/sprints/{sprintId}";
        var links = $"{sprintBase}/tasks";
        await AttachAsync(owner, links, taskId);
        await AttachAsync(owner, links, deletedId);
        Assert.Equal(2, await RemainingAsync(owner, sprintBase));
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PutAsJsonAsync(sprintBase, new { name = "Unauthorized" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PutAsJsonAsync(sprintBase, new { name = "Updated" })).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.DeleteAsync($"{links}/{taskId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.DeleteAsync($"{links}/{taskId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"{links}/{taskId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.DeleteAsync($"{links}/{taskId}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync($"/api/tasks/{taskId}")).StatusCode);
        Assert.Equal(1, await RemainingAsync(owner, sprintBase));

        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsync($"{sprintBase}/start", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PutAsJsonAsync(sprintBase, new { name = "Active" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.DeleteAsync(sprintBase)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/tasks/{deletedId}")).StatusCode);
        Assert.Equal(0, await RemainingAsync(owner, sprintBase));
        Assert.Equal(HttpStatusCode.NotFound, (await owner.DeleteAsync($"{links}/{deletedId}")).StatusCode);

        await AttachAsync(owner, links, taskId);
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsync($"{sprintBase}/complete", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.DeleteAsync($"{links}/{taskId}")).StatusCode);
        Assert.Equal(1, await RemainingAsync(owner, sprintBase));

        var plannedId = await CreateAsync(owner, sprintPath, new { name = "Planned" });
        await AttachAsync(owner, $"/api/sprints/{plannedId}/tasks", taskId);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/sprints/{plannedId}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync($"/api/tasks/{taskId}")).StatusCode);

        if (api.UsesPostgres)
        {
            var first = await CreateAsync(owner, sprintPath, new { name = "Round 1" });
            var second = await CreateAsync(owner, sprintPath, new { name = "Round 2" });
            var starts = await Task.WhenAll(
                owner.PostAsync($"/api/sprints/{first}/start", null),
                owner.PostAsync($"/api/sprints/{second}/start", null));
            Assert.Single(starts, response => response.StatusCode == HttpStatusCode.OK);
            Assert.Single(starts, response => response.StatusCode == HttpStatusCode.Conflict);
        }
    }

    private static async Task AttachAsync(HttpClient client, string path, Guid taskId)
    {
        using var response = await client.PostAsJsonAsync(path, new { taskId });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private static async Task<int> RemainingAsync(HttpClient client, string path) =>
        (await client.GetFromJsonAsync<SprintBurndownDto>($"{path}/burndown"))!.RemainingTasks;

    private sealed record SprintDates(DateTime StartDate, DateTime EndDate);
}
