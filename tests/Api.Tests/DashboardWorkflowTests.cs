using System.Net;
using System.Net.Http.Json;
using Dashboard.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Projects.Infrastructure.Persistence;
using Sprints.Application.Sprints;
using TaskManagement.Application.Tasks;
using static Api.Tests.WorkflowApiFactory;

namespace Api.Tests;

public sealed class DashboardWorkflowTests
{
    [Fact]
    public async Task Archived_project_retains_tasks_and_clears_current_dashboard_totals()
    {
        await using var api = new WorkflowApiFactory();
        using var owner = api.CreateClient();
        await LoginAsync(owner, "archived-dashboard@example.test");
        var project = await CreateAsync(owner, "/api/projects", new { name = "Archive dashboard" });
        var path = $"/api/projects/{project}";
        var task = await CreateAsync(owner, path + "/tasks", new { title = "Retained task", priority = "Low" });
        var before = (await owner.GetFromJsonAsync<ProjectDashboardDto>(path + "/dashboard"))!;
        Assert.Equal(1, before.Tasks.Total);
        using var archive = await owner.DeleteAsync(path);
        Assert.Equal(HttpStatusCode.NoContent, archive.StatusCode);
        var after = (await owner.GetFromJsonAsync<ProjectDashboardDto>(path + "/dashboard"))!;
        Assert.Equal(new DashboardTaskCounts(0, 0, 0, 0, 0, 0), after.Tasks);
        Assert.Empty(after.ByAssignee);
        Assert.Null(after.ActiveSprint);
        using var retained = await owner.GetAsync($"/api/tasks/{task}");
        Assert.Equal(HttpStatusCode.OK, retained.StatusCode);
    }

    [Fact]
    public async Task DashboardAgreesWithEveryTaskPageAndSprintAfterSoftDelete()
    {
        await using var api = new WorkflowApiFactory();
        using var owner = api.CreateClient();
        using var viewer = api.CreateClient();
        await LoginAsync(owner, "dashboard-owner@example.test");
        var viewerId = await LoginAsync(viewer, "dashboard-viewer@example.test");

        var project = await CreateAsync(owner, "/api/projects", new { name = "Dashboard regression" });
        var projectPath = $"/api/projects/{project}";
        var dashboardPath = $"{projectPath}/dashboard";
        var taskPath = $"{projectPath}/tasks";
        var otherProject = await CreateAsync(owner, "/api/projects", new { name = "Separate project" });
        var otherTask = await CreateAsync(owner, $"/api/projects/{otherProject}/tasks", new { title = "Other project", priority = "Low" });
        using var addViewer = await owner.PostAsJsonAsync($"{projectPath}/members", new { userId = viewerId, role = "Viewer" });
        Assert.Equal(HttpStatusCode.Created, addViewer.StatusCode);

        var empty = (await viewer.GetFromJsonAsync<ProjectDashboardDto>(dashboardPath))!;
        Assert.Equal(0, empty.Tasks.Total);
        Assert.Empty(empty.ByAssignee);
        Assert.Null(empty.ActiveSprint);

        var ids = new List<Guid>();
        var overdue = DateTime.UtcNow.AddDays(-2);
        for (var index = 0; index < 123; index++)
            ids.Add(await CreateAsync(owner, taskPath, new
            {
                title = $"Công việc {index:D3}", priority = "Low", dueDate = overdue,
                estimatedHours = index % 2 == 0 ? (double?)null : 2.5,
            }));

        var keepDone = ids[0];
        var deleteLater = ids[1];
        var keepOpen = ids[2];
        var keepDoneTask = (await owner.GetFromJsonAsync<TaskDto>($"/api/tasks/{keepDone}"))!;
        using var complete = await owner.PatchAsJsonAsync($"/api/tasks/{keepDone}/status",
            new { status = "Done", version = keepDoneTask.Version });
        complete.EnsureSuccessStatusCode();

        var sprint = await CreateAsync(owner, $"{projectPath}/sprints", new { name = "Dashboard sprint" });
        var sprintPath = $"/api/sprints/{sprint}";
        foreach (var taskId in new[] { keepDone, deleteLater, keepOpen })
        {
            using var attach = await owner.PostAsJsonAsync($"{sprintPath}/tasks", new { taskId });
            Assert.Equal(HttpStatusCode.Created, attach.StatusCode);
        }
        using var start = await owner.PostAsync($"{sprintPath}/start", null);
        start.EnsureSuccessStatusCode();

        Assert.Equal(123, (await viewer.GetFromJsonAsync<ProjectDashboardDto>(dashboardPath))!.Tasks.Total);
        using var delete = await owner.DeleteAsync($"/api/tasks/{deleteLater}");
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);

        var dashboard = (await viewer.GetFromJsonAsync<ProjectDashboardDto>(dashboardPath))!;
        Assert.Equal(new DashboardTaskCounts(122, 121, 0, 1, 121, 0.82), dashboard.Tasks);
        Assert.Equal(122, Assert.Single(dashboard.ByAssignee).Total);
        var pages = new List<TaskDto>();
        foreach (var page in Enumerable.Range(1, 3))
        {
            var result = (await viewer.GetFromJsonAsync<PagedResult<TaskDto>>($"{taskPath}?page={page}&pageSize=50"))!;
            Assert.Equal(dashboard.Tasks.Total, result.TotalCount);
            pages.AddRange(result.Items);
        }
        Assert.Equal(ids.Where(id => id != deleteLater).Order(), pages.Select(task => task.Id).Order());
        Assert.DoesNotContain(pages, task => task.Id == otherTask);
        Assert.Null(pages.Single(task => task.Id == keepOpen).EstimatedHours);

        var done = (await viewer.GetFromJsonAsync<PagedResult<TaskDto>>($"{taskPath}?status=Done"))!;
        Assert.Equal(dashboard.Tasks.Done, done.TotalCount);
        Assert.Equal(keepDone, Assert.Single(done.Items).Id);

        var burndown = (await viewer.GetFromJsonAsync<SprintBurndownDto>($"{sprintPath}/burndown"))!;
        Assert.Equal(new SprintBurndownDto(sprint, 2, 1, 1), burndown);
        var overview = Assert.IsType<Sprints.Contracts.ActiveSprintOverview>(dashboard.ActiveSprint);
        Assert.Equal((burndown.TotalTasks, burndown.CompletedTasks, burndown.RemainingTasks),
            (overview.TotalTasks, overview.CompletedTasks, overview.RemainingTasks));

        // Projects currently has no membership-removal route. Apply that state in the test database,
        // then verify the same logged-in viewer loses access through HTTP.
        await using var scope = api.Services.CreateAsyncScope();
        var projects = scope.ServiceProvider.GetRequiredService<ProjectsDbContext>();
        var membership = await projects.ProjectMembers.SingleAsync(row => row.ProjectId == project && row.UserId == viewerId);
        projects.ProjectMembers.Remove(membership);
        await projects.SaveChangesAsync();
        using var revokedDashboard = await viewer.GetAsync(dashboardPath);
        using var revokedTasks = await viewer.GetAsync(taskPath);
        Assert.Equal(HttpStatusCode.Forbidden, revokedDashboard.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, revokedTasks.StatusCode);
    }
}
