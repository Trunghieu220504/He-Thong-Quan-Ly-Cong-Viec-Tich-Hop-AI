using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using EventBus;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Notifications.Domain.Entities;
using Notifications.Infrastructure.Persistence;
using RiskAI.Application.Scanning;
using RiskAI.Contracts;
using RiskAI.Domain;
using RiskAI.Infrastructure.Persistence;
using RiskAI.Infrastructure.Scanning;
using TaskManagement.Contracts;
using static Api.Tests.WorkflowApiFactory;

namespace Api.Tests;

public sealed class RiskNotificationWorkflowTests
{
    [Fact]
    public async Task High_risk_is_sent_once_to_current_members_and_a_stale_task_version_is_rejected()
    {
        await using var api = new WorkflowApiFactory();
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

        await using var scope = api.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var clock = new AdjustableClock(DateTimeOffset.UtcNow.AddMinutes(-3));
        var tasks = new TaskSource(services.GetRequiredService<ITaskModuleApi>(), taskId);
        var contexts = services.GetRequiredService<IDbContextFactory<RiskAiDbContext>>();
        var store = new TaskRiskStore(contexts, clock);
        var scanner = new RiskScanner(tasks, new HighPredictor(), store, clock);
        var settings = new RiskScanOptions(10, 1, TimeSpan.FromSeconds(2), TimeSpan.FromHours(24));
        Assert.Equal(1, (await scanner.RunAsync(settings, default)).AlertsQueued);
        clock.Now = clock.Now.AddMinutes(1);
        Assert.Equal(0, (await scanner.RunAsync(settings, default)).AlertsQueued);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"{members}/{formerId}")).StatusCode);

        var bus = services.GetRequiredService<IStrictIntegrationEventBus>();
        var handlers = services.GetServices<IIntegrationEventHandler<TaskHighRiskIntegrationEvent>>();
        var dispatcher = new RiskOutboxDispatcher(contexts, tasks, bus, handlers, clock, NullLogger<RiskOutboxDispatcher>.Instance);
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

    private sealed class HighPredictor : IApprovedRiskPredictor
    {
        public Task<(RiskLevel Level, string ModelVersion)> PredictAsync(RiskAiRequest request, CancellationToken ct) =>
            Task.FromResult((RiskLevel.High, "test-model"));
    }

    private sealed class AdjustableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class TaskSource(ITaskModuleApi tasks, Guid taskId) : IRiskScanTasks
    {
        public async Task<RiskScanPage> ReadPageAsync(string? cursor, int limit, CancellationToken ct) =>
            new([(await GetCurrentAsync(taskId, ct))!], null);

        public async Task<RiskScanTask?> GetCurrentAsync(Guid id, CancellationToken ct)
        {
            var row = await tasks.GetTaskAsync(id, ct);
            return row is null ? null : new RiskScanTask(row.Id, row.ProjectId, row.Version,
                row.DueDate is { } due ? new DateTimeOffset(DateTime.SpecifyKind(due, DateTimeKind.Utc)) : null,
                row.AssigneeId, row.EstimatedHours, row.ProgressPercent, row.Status != ProjectTaskStatus.Done);
        }
    }
}
