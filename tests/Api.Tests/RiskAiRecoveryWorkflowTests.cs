using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dashboard.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using RiskAI.Api.Endpoints;
using RiskAI.Application.Risk;
using Sprints.Application.Sprints;
using TaskManagement.Application.Tasks;
using static Api.Tests.WorkflowApiFactory;

namespace Api.Tests;

public sealed class RiskAiRecoveryWorkflowTests
{
    [Fact]
    public async Task ApiKeepsProjectTasksAndSprintUsableThroughAiOutageAndTimeout()
    {
        await using var ai = WebApplication.CreateSlimBuilder().Build();
        var responseStatus = StatusCodes.Status503ServiceUnavailable;
        var recoveredFeatures = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
        ai.MapPost("/predict-delay", async (JsonElement features, HttpContext context) =>
        {
            var status = Volatile.Read(ref responseStatus);
            if (status == StatusCodes.Status408RequestTimeout)
                await Task.Delay(Timeout.InfiniteTimeSpan, context.RequestAborted);
            if (status != StatusCodes.Status200OK)
                return Results.StatusCode(status);

            recoveredFeatures.TrySetResult(features.GetProperty("progress_percent").GetDouble());
            return Results.Json(new { risk = "high" });
        });
        ai.Urls.Add("http://127.0.0.1:0");
        await ai.StartAsync();

        await using var api = new WorkflowApiFactory(new Uri(ai.Urls.Single()));
        using var owner = api.CreateClient();
        await LoginAsync(owner, "risk-recovery-owner@example.test");
        var project = await CreateAsync(owner, "/api/projects", new { name = "Risk recovery" });
        var projectPath = $"/api/projects/{project}";
        var tasks = $"{projectPath}/tasks";
        var task = await CreateAsync(owner, tasks, new { title = "Persistent task", priority = "Low", estimatedHours = 8 });
        var disposable = await CreateAsync(owner, tasks, new { title = "Disposable task", priority = "Low" });
        var taskPath = $"/api/tasks/{task}";
        var currentTask = (await owner.GetFromJsonAsync<TaskDto>(taskPath))!;
        var sprint = await CreateAsync(owner, $"{projectPath}/sprints", new { name = "Sprint during outage" });
        var sprintPath = $"/api/sprints/{sprint}";

        await AssertUnavailableAsync(owner, $"{taskPath}/risk");
        await AssertUnavailableAsync(owner, $"{projectPath}/risks");
        using var update = await owner.PutAsJsonAsync(taskPath, new
        {
            title = "Edited during outage", priority = "Low", estimatedHours = 8, progressPercent = 65,
            version = currentTask.Version,
        });
        update.EnsureSuccessStatusCode();
        using var attach = await owner.PostAsJsonAsync($"{sprintPath}/tasks", new { taskId = task });
        Assert.Equal(HttpStatusCode.Created, attach.StatusCode);
        using var start = await owner.PostAsync($"{sprintPath}/start", null);
        start.EnsureSuccessStatusCode();
        using var delete = await owner.DeleteAsync($"/api/tasks/{disposable}");
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);

        Volatile.Write(ref responseStatus, StatusCodes.Status408RequestTimeout);
        await AssertUnavailableAsync(owner, $"{taskPath}/risk");
        using var readProject = await owner.GetAsync(projectPath);
        Assert.Equal(HttpStatusCode.OK, readProject.StatusCode);
        Assert.Equal(65, (await owner.GetFromJsonAsync<TaskDto>(taskPath))!.ProgressPercent);
        Assert.Equal(1, (await owner.GetFromJsonAsync<ProjectDashboardDto>($"{projectPath}/dashboard"))!.Tasks.Total);
        Assert.Equal(1, (await owner.GetFromJsonAsync<SprintBurndownDto>($"{sprintPath}/burndown"))!.RemainingTasks);

        Volatile.Write(ref responseStatus, StatusCodes.Status200OK);
        var risk = (await owner.GetFromJsonAsync<TaskRiskDto>($"{taskPath}/risk"))!;
        Assert.Equal(task, risk.TaskId);
        Assert.Equal("high", risk.Risk);
        Assert.True(recoveredFeatures.Task.IsCompletedSuccessfully);
        Assert.Equal(65, await recoveredFeatures.Task);
    }

    private static async Task AssertUnavailableAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var problem = (await response.Content.ReadFromJsonAsync<JsonElement>());
        Assert.Equal(RiskAIEndpoints.AiUnavailableTitle, problem.GetProperty("title").GetString());
        Assert.False(problem.TryGetProperty("risk", out _));
    }
}
