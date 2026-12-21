using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using EventBus;
using Infrastructure.Persistence.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Notifications.Contracts;
using Notifications.Infrastructure.Delivery;
using Notifications.Infrastructure.Persistence;
using TaskManagement.Contracts;
using TaskManagement.Contracts.Events;
using TaskManagement.Infrastructure.Outbox;
using TaskManagement.Infrastructure.Persistence;
using static Api.Tests.WorkflowApiFactory;

namespace Api.Tests;

public sealed class NotificationsWorkflowTests
{
    [Fact]
    public async Task Deadline_notification_reaches_only_assignee_once_and_can_be_paged_and_read()
    {
        await using var api = new WorkflowApiFactory();
        using var assignee = api.CreateClient();
        using var other = api.CreateClient();
        using var anonymous = api.CreateClient();
        var email = $"assignee-{Guid.NewGuid():N}@example.test";
        var userId = await LoginAsync(assignee, email);
        await LoginAsync(other, "other@example.test");

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/notifications")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await anonymous.PostAsync("/hubs/notifications/negotiate?negotiateVersion=1", null)).StatusCode);

        using var socket = new ClientWebSocket();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var hub = new UriBuilder(assignee.BaseAddress!)
        {
            Scheme = "ws",
            Path = "/hubs/notifications",
            Query = $"access_token={Uri.EscapeDataString(assignee.DefaultRequestHeaders.Authorization!.Parameter!)}"
        };
        await socket.ConnectAsync(hub.Uri, timeout.Token);
        await socket.SendAsync(Encoding.UTF8.GetBytes("{\"protocol\":\"json\",\"version\":1}\u001e"),
            WebSocketMessageType.Text, true, timeout.Token);
        Assert.Equal("{}\u001e", await ReceiveAsync(socket, timeout.Token));

        var projectId = await CreateAsync(assignee, "/api/projects", new { name = "Reminders" });
        var now = DateTime.UtcNow;
        var taskId = await CreateAsync(assignee, $"/api/projects/{projectId}/tasks",
            new { title = "Due today", priority = "Low", assigneeId = userId, dueDate = now.AddHours(1) });

        await using var scope = api.Services.CreateAsyncScope();
        var tasks = scope.ServiceProvider.GetRequiredService<ITaskModuleApi>();
        if (api.UsesPostgres)
        {
            await using var parallel = api.Services.CreateAsyncScope();
            var otherScanner = parallel.ServiceProvider.GetRequiredService<ITaskModuleApi>();
            var counts = await Task.WhenAll(tasks.QueueDueSoonRemindersAsync(now), otherScanner.QueueDueSoonRemindersAsync(now));
            Assert.Equal(1, counts.Sum());
        }
        else
        {
            Assert.Equal(1, await tasks.QueueDueSoonRemindersAsync(now));
        }
        Assert.Equal(0, await tasks.QueueDueSoonRemindersAsync(now));

        var outbox = api.Services.GetRequiredService<OutboxProcessor>();
        Assert.Equal(1, await outbox.ProcessPendingAsync(timeout.Token));
        var delivery = api.Services.GetRequiredService<NotificationDeliveryWorker>();
        var notifications = scope.ServiceProvider.GetRequiredService<NotificationsDbContext>();
        Assert.Equal(2, await notifications.Deliveries.CountAsync(timeout.Token));
        await delivery.ProcessPendingAsync(timeout.Token);
        using var push = JsonDocument.Parse((await ReceiveAsync(socket, timeout.Token)).TrimEnd('\u001e'));
        Assert.Equal("notificationReceived", push.RootElement.GetProperty("target").GetString());
        var notification = push.RootElement.GetProperty("arguments")[0].Deserialize<NotificationDto>(JsonSerializerOptions.Web)!;
        Assert.Equal("TaskDueSoon", notification.Type);
        Assert.Equal(taskId, notification.TaskId);
        Assert.Equal(projectId, notification.ProjectId);

        var db = scope.ServiceProvider.GetRequiredService<TaskManagementDbContext>();
        var payload = await db.OutboxMessages
            .Where(message => message.EventType == typeof(TaskDueSoonIntegrationEvent).FullName)
            .Select(message => message.Payload).SingleAsync(timeout.Token);
        var @event = JsonSerializer.Deserialize<TaskDueSoonIntegrationEvent>(payload, OutboxMessage.JsonOptions)!;
        var bus = scope.ServiceProvider.GetRequiredService<IStrictIntegrationEventBus>();
        await bus.PublishAsync(@event, timeout.Token);
        Assert.Equal(2, await notifications.Deliveries.CountAsync(timeout.Token));
        await delivery.ProcessPendingAsync(timeout.Token);
        await AssertMailHogReceivedOneAsync(api.MailHogUrl, email);

        var list = (await assignee.GetFromJsonAsync<NotificationPage>("/api/notifications"))!;
        Assert.Equal(notification.Id, Assert.Single(list.Items).Id);
        Assert.Empty((await other.GetFromJsonAsync<NotificationPage>("/api/notifications"))!.Items);

        var markRead = $"/api/notifications/{notification.Id}/read";
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PatchAsync(markRead, null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PatchAsync(markRead, null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await assignee.PatchAsync(markRead, null)).StatusCode);
        await bus.PublishAsync(@event with { EventId = Guid.NewGuid(), OccurredAtUtc = now.AddSeconds(1) }, timeout.Token);

        var first = (await assignee.GetFromJsonAsync<NotificationPage>("/api/notifications?pageSize=1"))!;
        var second = (await assignee.GetFromJsonAsync<NotificationPage>("/api/notifications?pageSize=1&page=2"))!;
        var unread = (await assignee.GetFromJsonAsync<NotificationPage>("/api/notifications?unreadOnly=true"))!;
        Assert.Equal(2, first.TotalCount);
        Assert.Equal(notification.Id, Assert.Single(second.Items).Id);
        Assert.True(second.Items[0].IsRead);
        Assert.Equal(1, unread.TotalCount);
        Assert.Equal(Assert.Single(first.Items).Id, Assert.Single(unread.Items).Id);
    }

    private static async Task<string> ReceiveAsync(ClientWebSocket socket, CancellationToken ct)
    {
        using var payload = new MemoryStream();
        var buffer = new byte[4096];
        WebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
            Assert.Equal(WebSocketMessageType.Text, result.MessageType);
            payload.Write(buffer, 0, result.Count);
        } while (!result.EndOfMessage);
        return Encoding.UTF8.GetString(payload.ToArray());
    }

    private static async Task AssertMailHogReceivedOneAsync(string? mailHogUrl, string email)
    {
        if (mailHogUrl is null)
            return;

        using var client = new HttpClient { BaseAddress = new Uri(mailHogUrl) };
        using var result = await client.GetFromJsonAsync<JsonDocument>($"/api/v2/search?kind=to&query={Uri.EscapeDataString(email)}");
        Assert.Equal(1, result!.RootElement.GetProperty("total").GetInt32());
    }

    private sealed record NotificationPage(NotificationDto[] Items, int TotalCount);
}
