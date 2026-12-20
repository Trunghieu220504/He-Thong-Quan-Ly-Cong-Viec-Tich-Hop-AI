using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using EventBus;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Notifications.Domain.Entities;
using Notifications.Infrastructure.Delivery;
using Notifications.Infrastructure.Persistence;
using TaskManagement.Contracts.Events;
using TaskManagement.Domain.Entities;
using TaskManagement.Domain.Enums;
using TaskManagement.Infrastructure.Persistence;
using static Api.Tests.WorkflowApiFactory;

namespace Api.Tests;

public sealed class NotificationDeliveryWorkflowTests
{
    [Fact]
    public async Task Worker_discards_a_queued_reminder_after_the_deadline_changes()
    {
        await using var api = new WorkflowApiFactory();
        using var user = api.CreateClient();
        var userId = await LoginAsync(user, "stale-reminder@example.test");
        var project = await CreateAsync(user, "/api/projects", new { name = "Changed deadline" });
        var now = DateTime.UtcNow;
        var due = DateTime.UnixEpoch.AddSeconds((long)(now.AddHours(1) - DateTime.UnixEpoch).TotalSeconds);
        var task = await CreateAsync(user, $"/api/projects/{project}/tasks",
            new { title = "Deadline", priority = "Low", assigneeId = userId, dueDate = due });
        await using var scope = api.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IStrictIntegrationEventBus>();
        await bus.PublishAsync(new TaskDueSoonIntegrationEvent(Guid.NewGuid(), now, task, project, "Deadline", userId, due));
        var db = scope.ServiceProvider.GetRequiredService<NotificationsDbContext>();
        Assert.Equal(2, await db.Deliveries.CountAsync());

        using var edited = await user.PutAsJsonAsync($"/api/tasks/{task}",
            new { title = "Deadline", priority = "Low", dueDate = due.AddHours(1), version = 1 });
        edited.EnsureSuccessStatusCode();
        await api.Services.GetRequiredService<NotificationDeliveryWorker>().ProcessPendingAsync();
        Assert.All(await db.Deliveries.AsNoTracking().ToListAsync(), delivery =>
        {
            Assert.NotNull(delivery.AbandonedAtUtc);
            Assert.Null(delivery.CompletedAtUtc);
        });
    }

    [Fact]
    public async Task Worker_restarts_and_retries_only_the_failed_smtp_channel()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        using var smtp = new TcpListener(IPAddress.Loopback, port);
        await using var api = new WorkflowApiFactory(smtpPort: port);
        using var user = api.CreateClient();
        var userId = await LoginAsync(user, "retry@example.test");
        var projectId = await CreateAsync(user, "/api/projects", new { name = "Retry" });
        var now = DateTime.UtcNow;
        var dueDate = DateTime.UnixEpoch.AddSeconds((long)(now.AddHours(1) - DateTime.UnixEpoch).TotalSeconds);
        await using var scope = api.Services.CreateAsyncScope();
        var tasks = scope.ServiceProvider.GetRequiredService<TaskManagementDbContext>();
        var task = ProjectTask.Create(projectId, "Retry", null, TaskPriority.Low, userId, dueDate, userId).Value!;
        tasks.Tasks.Add(task);
        await tasks.SaveChangesAsync();
        var notice = new TaskDueSoonIntegrationEvent(Guid.NewGuid(), now, task.Id, projectId, "Retry", userId, dueDate);

        var bus = scope.ServiceProvider.GetRequiredService<IStrictIntegrationEventBus>();
        var db = scope.ServiceProvider.GetRequiredService<NotificationsDbContext>();
        await bus.PublishAsync(notice);
        var pending = await db.Deliveries.AsNoTracking().ToArrayAsync();
        Assert.Equal(2, pending.Length);
        Assert.All(pending, d => Assert.Null(d.CompletedAtUtc));

        var worker = api.Services.GetRequiredService<NotificationDeliveryWorker>();
        await worker.ProcessPendingAsync();
        var signalR = await db.Deliveries.AsNoTracking().SingleAsync(d => d.Channel == NotificationChannel.SignalR);
        var failedMail = await db.Deliveries.AsNoTracking().SingleAsync(d => d.Channel == NotificationChannel.Email);
        Assert.NotNull(signalR.CompletedAtUtc);
        Assert.Null(failedMail.CompletedAtUtc);
        Assert.Equal(1, failedMail.FailedAttempts);
        Assert.NotNull(failedMail.LastError);
        await bus.PublishAsync(notice);

        smtp.Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var receiving = ReceiveEmailAsync(smtp, timeout.Token);
        var clock = new FixedClock(new DateTimeOffset(DateTime.UtcNow.AddMinutes(1)));
        using var restarted = new NotificationDeliveryWorker(api.Services.GetRequiredService<IServiceScopeFactory>(),
            api.Services.GetRequiredService<IOptions<NotificationDeliveryOptions>>(), clock,
            NullLogger<NotificationDeliveryWorker>.Instance);
        await restarted.ProcessPendingAsync(timeout.Token);
        Assert.Contains("retry@example.test", await receiving);
        var completedMail = await db.Deliveries.AsNoTracking().SingleAsync(d => d.Channel == NotificationChannel.Email);
        Assert.NotNull(completedMail.CompletedAtUtc);
        Assert.Equal(1, completedMail.FailedAttempts);
        Assert.Null(completedMail.LastError);
        Assert.Equal(signalR.CompletedAtUtc,
            (await db.Deliveries.AsNoTracking().SingleAsync(d => d.Channel == NotificationChannel.SignalR)).CompletedAtUtc);
        Assert.Equal(1, await db.Notifications.CountAsync());
        var unread = await user.GetFromJsonAsync<UnreadCount>("/api/notifications/unread-count");
        Assert.Equal(1, unread!.Count);
        await restarted.ProcessPendingAsync(timeout.Token);
        Assert.False(smtp.Pending());

        Assert.True(task.ChangeStatus(ProjectTaskStatus.Done).IsSuccess);
        await tasks.SaveChangesAsync();
        await bus.PublishAsync(notice with { EventId = Guid.NewGuid() });
        Assert.Equal(1, await db.Notifications.CountAsync());
    }

    private static async Task<string> ReceiveEmailAsync(TcpListener smtp, CancellationToken ct)
    {
        using var connection = await smtp.AcceptTcpClientAsync(ct);
        using var stream = connection.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
        await using var writer = new StreamWriter(stream, Encoding.ASCII, leaveOpen: true) { AutoFlush = true, NewLine = "\r\n" };
        await writer.WriteLineAsync("220 localhost test SMTP");
        var recipient = "";
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            if (line.StartsWith("RCPT TO:", StringComparison.OrdinalIgnoreCase))
                recipient = line;
            if (line == "QUIT")
            {
                await writer.WriteLineAsync("221 closing");
                return recipient;
            }
            if (line == "DATA")
            {
                await writer.WriteLineAsync("354 end with a dot");
                while (await reader.ReadLineAsync(ct) is { } part && part != ".") { }
            }
            await writer.WriteLineAsync("250 OK");
        }
        return recipient;
    }

    private sealed record UnreadCount(int Count);
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
