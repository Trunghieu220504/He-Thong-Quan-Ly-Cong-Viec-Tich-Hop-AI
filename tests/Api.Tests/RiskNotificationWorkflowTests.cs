using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using EventBus;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Notifications.Domain.Entities;
using Notifications.Infrastructure.Persistence;
using RiskAI.Application.Scanning;
using RiskAI.Contracts;
using RiskAI.Infrastructure.Scanning;
using static Api.Tests.WorkflowApiFactory;

namespace Api.Tests;

public sealed class RiskNotificationWorkflowTests
{
    [Fact]
    public async Task High_risk_is_sent_once_to_current_members_and_a_stale_task_version_is_rejected()
    {
        await using var ai = WebApplication.CreateSlimBuilder().Build();
        var highTaskId = Guid.Empty;
        var approved = 0;
        ai.MapPost("/predict-delay", (JsonElement features) => Results.Json(new
        {
            risk = features.GetProperty("task_id").GetGuid() == highTaskId ? "high" : "low",
            model_version = "test-model",
            approved_for_alerts = Volatile.Read(ref approved) == 1
        }));
        ai.Urls.Add("http://127.0.0.1:0");
        await ai.StartAsync();

        var clock = new AdjustableClock(DateTimeOffset.UtcNow.AddMinutes(-3));
        await using var api = new ClockedRiskWorkflowApi(new Uri(ai.Urls.Single()), clock);
        using var owner = api.CreateClient();
        using var admin = api.CreateClient();
        using var former = api.CreateClient();
        var ownerId = await LoginAsync(owner, "risk-owner@example.test");
        var adminId = await LoginAsync(admin, "risk-admin@example.test");
        var formerId = await LoginAsync(former, "risk-former@example.test");
        var projectId = await CreateAsync(owner, "/api/projects", new { name = "High risk" });
        var members = $"/api/projects/{projectId}/members";
        using var addAdmin = await owner.PostAsJsonAsync(members, new { userId = adminId, role = "Admin" });
        addAdmin.EnsureSuccessStatusCode();
        using var addFormer = await owner.PostAsJsonAsync(members, new { userId = formerId, role = "Admin" });
        addFormer.EnsureSuccessStatusCode();
        var taskId = await CreateAsync(owner, $"/api/projects/{projectId}/tasks",
            new { title = "Risk test", priority = "Low", assigneeId = ownerId, dueDate = DateTime.UtcNow.AddHours(3) });
        highTaskId = taskId;
        await CreateAsync(owner, $"/api/projects/{projectId}/tasks",
            new { title = "Second page", priority = "Low", dueDate = DateTime.UtcNow.AddDays(2) });
        await CreateAsync(owner, $"/api/projects/{projectId}/tasks",
            new { title = "Already overdue", priority = "Low", dueDate = DateTime.UtcNow.AddDays(-2) });

        await using var scope = api.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var tasks = services.GetRequiredService<IRiskScanTasks>();
        var scanner = services.GetRequiredService<RiskScanner>();
        var settings = new RiskScanOptions(1, 1, TimeSpan.FromSeconds(2), TimeSpan.FromHours(24));
        var unapproved = await scanner.RunAsync(settings, default);
        Assert.Equal(new RiskScanResult(0, 0, 2), unapproved);
        Volatile.Write(ref approved, 1);
        Assert.Equal(new RiskScanResult(2, 1, 0), await scanner.RunAsync(settings, default));
        clock.Now = clock.Now.AddMinutes(1);
        Assert.Equal(0, (await scanner.RunAsync(settings, default)).AlertsQueued);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"{members}/{formerId}")).StatusCode);

        var bus = services.GetRequiredService<IStrictIntegrationEventBus>();
        var dispatcher = services.GetRequiredService<RiskOutboxDispatcher>();
        await dispatcher.DispatchAsync(10, default);
        await dispatcher.DispatchAsync(10, default);

        var notificationDb = services.GetRequiredService<NotificationsDbContext>();
        var notices = await notificationDb.Notifications.AsNoTracking().ToListAsync();
        Assert.Equal(2, notices.Count);
        Assert.Equal(new[] { ownerId, adminId }.Order(), notices.Select(n => n.UserId).Order());
        Assert.All(notices, n => Assert.Equal(NotificationTypes.TaskHighRisk, n.Type));
        Assert.Equal(4, await notificationDb.Deliveries.CountAsync());
        var ownerNotice = notices.Single(n => n.UserId == ownerId);
        Assert.Equal(HttpStatusCode.NotFound, (await former.PatchAsync($"/api/notifications/{ownerNotice.Id}/read", null)).StatusCode);
        var unread = await owner.GetFromJsonAsync<JsonElement>("/api/notifications/unread-count");
        Assert.Equal(1, unread.GetProperty("count").GetInt32());

        var task = (await tasks.GetCurrentAsync(taskId, default))!;
        var asOf = ownerNotice.RiskAlertedAtUtc!.Value;
        using var complete = await owner.PatchAsJsonAsync($"/api/tasks/{taskId}/status", new { status = "Done", version = task.TaskVersion });
        complete.EnsureSuccessStatusCode();
        await bus.PublishAsync(new TaskHighRiskIntegrationEvent(Guid.NewGuid(), DateTime.UtcNow, taskId, projectId,
            task.TaskVersion, task.DueAtUtc!.Value, ownerId, asOf, "test-model"));
        Assert.Equal(2, await notificationDb.Notifications.CountAsync(n => n.Type == NotificationTypes.TaskHighRisk));
    }

    private sealed class AdjustableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class ClockedRiskWorkflowApi(Uri aiService, AdjustableClock clock) : WorkflowApiFactory(aiService)
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureServices(services => services.AddSingleton<TimeProvider>(clock));
        }
    }
}
