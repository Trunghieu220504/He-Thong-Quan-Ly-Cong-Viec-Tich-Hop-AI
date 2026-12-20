using System.Net;
using System.Net.Mail;
using System.Net.Sockets;
using Microsoft.Extensions.Configuration;
using Notifications.Infrastructure.Email;
using Identity.Contracts;
using Notifications.Application.Abstractions;
using Notifications.Application.EventHandlers;
using Notifications.Contracts;
using Notifications.Domain.Entities;
using TaskManagement.Contracts;
using TaskManagement.Contracts.Events;

namespace Notifications.Tests;

public sealed class NotificationsModuleTests
{
    [Fact]
    public async Task TaskAssignedHandler_CreatesNotification_AndIsIdempotentOnDuplicateEventId()
    {
        var repo = new FakeNotificationRepository();
        var identity = new FakeIdentityModuleApi();
        var handler = new TaskAssignedNotificationHandler(repo, identity);
        var eventId = Guid.NewGuid();
        var assigneeId = Guid.NewGuid();
        var actorId = Guid.NewGuid();

        var ev = new TaskAssignedIntegrationEvent(
            eventId,
            DateTime.UtcNow,
            Guid.NewGuid(),
            Guid.NewGuid(),
            "Cài đặt Notifications",
            assigneeId,
            null,
            actorId);

        await handler.Handle(ev);
        await handler.Handle(ev); // Gửi trùng lần 2 cùng EventId

        Assert.Single(repo.Items);
        Assert.Equal(assigneeId, repo.Items[0].UserId);
        Assert.Equal(NotificationTypes.TaskAssigned, repo.Items[0].Type);
    }

    [Fact]
    public async Task TaskAssignedHandler_Skips_WhenUnassignedOrSelfAssigned()
    {
        var repo = new FakeNotificationRepository();
        var identity = new FakeIdentityModuleApi();
        var handler = new TaskAssignedNotificationHandler(repo, identity);
        var userId = Guid.NewGuid();

        // 1. Bỏ gán (AssigneeId = null)
        await handler.Handle(new TaskAssignedIntegrationEvent(
            Guid.NewGuid(), DateTime.UtcNow, Guid.NewGuid(), Guid.NewGuid(),
            "Task 1", null, userId, userId));

        // 2. Tự gán cho chính mình (AssigneeId == ChangedBy)
        await handler.Handle(new TaskAssignedIntegrationEvent(
            Guid.NewGuid(), DateTime.UtcNow, Guid.NewGuid(), Guid.NewGuid(),
            "Task 2", userId, null, userId));

        Assert.Empty(repo.Items);
    }

    [Fact]
    public async Task TaskStatusChangedHandler_NotifiesAssigneeAndCreator_ExcludingActorAndDuplicates()
    {
        var repo = new FakeNotificationRepository();
        var identity = new FakeIdentityModuleApi();
        var handler = new TaskStatusChangedNotificationHandler(repo, identity);
        var creatorId = Guid.NewGuid();
        var assigneeAndActorId = Guid.NewGuid();

        var ev = new TaskStatusChangedIntegrationEvent(
            Guid.NewGuid(),
            DateTime.UtcNow,
            Guid.NewGuid(),
            Guid.NewGuid(),
            "Tích hợp SignalR",
            ProjectTaskStatus.Todo,
            ProjectTaskStatus.InProgress,
            AssigneeId: assigneeAndActorId,
            CreatedBy: creatorId,
            ChangedBy: assigneeAndActorId);

        await handler.Handle(ev);

        Assert.Single(repo.Items);
        Assert.Equal(creatorId, repo.Items[0].UserId);
        Assert.Equal(NotificationTypes.TaskStatusChanged, repo.Items[0].Type);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EmailSender_ReportsSmtpFailureOrTimeout(bool stall)
    {
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var port = ((IPEndPoint)server.LocalEndpoint).Port;
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Smtp:Host"] = "127.0.0.1",
            ["Smtp:Port"] = port.ToString(),
            ["Smtp:TimeoutSeconds"] = "1"
        }).Build();
        var sender = new SmtpNotificationEmailSender(config, new FakeIdentityModuleApi());
        var sending = sender.SendAsync(Guid.NewGuid(), "Test", "Message");
        using var peer = await server.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(5));
        if (!stall)
            peer.Close(); // The SMTP server disconnects before sending a greeting.

        // A silent server must also finish within the configured email timeout.
        var error = await Record.ExceptionAsync(() => sending.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(error is OperationCanceledException or SmtpException);
    }

    [Fact]
    public async Task TaskStatusChangedHandler_IsIdempotent_AndDeduplicatesRecipients()
    {
        var repo = new FakeNotificationRepository();
        var handler = new TaskStatusChangedNotificationHandler(repo, new FakeIdentityModuleApi());
        var recipient = Guid.NewGuid();
        var ev = new TaskStatusChangedIntegrationEvent(
            Guid.NewGuid(), DateTime.UtcNow, Guid.NewGuid(), Guid.NewGuid(), "Task",
            ProjectTaskStatus.Todo, ProjectTaskStatus.Done,
            AssigneeId: recipient, CreatedBy: recipient, ChangedBy: Guid.NewGuid());

        await handler.Handle(ev);
        await handler.Handle(ev);

        Assert.Single(repo.Items);
        Assert.Equal(recipient, repo.Items[0].UserId);
    }

    private sealed class FakeNotificationRepository : INotificationRepository
    {
        public List<Notification> Items { get; } = [];

        public Task<bool> TryAddIdempotentAsync(Notification notification, CancellationToken ct = default)
        {
            if (Items.Any(x => x.EventId == notification.EventId && x.UserId == notification.UserId))
                return Task.FromResult(false);

            Items.Add(notification);
            return Task.FromResult(true);
        }

        public Task<(IReadOnlyList<NotificationDto> Items, int TotalCount)> GetPagedByUserAsync(
            Guid userId, bool unreadOnly, int page, int pageSize, CancellationToken ct = default)
            => Task.FromResult<(IReadOnlyList<NotificationDto>, int)>(([], 0));

        public Task<int> GetUnreadCountAsync(Guid userId, CancellationToken ct = default)
            => Task.FromResult(Items.Count(x => x.UserId == userId && !x.IsRead));

        public Task<NotificationDto?> MarkAsReadAsync(Guid notificationId, Guid userId, CancellationToken ct = default)
            => Task.FromResult<NotificationDto?>(null);

        public Task MarkAllAsReadAsync(Guid userId, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    private sealed class FakeIdentityModuleApi : IIdentityModuleApi
    {
        public Task<bool> UserExistsAsync(Guid userId, CancellationToken ct = default)
            => Task.FromResult(true);

        public Task<IReadOnlyDictionary<Guid, UserSummary>> GetUserSummariesAsync(
            IReadOnlyCollection<Guid> ids, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<UserSummary?> GetUserSummaryAsync(Guid userId, CancellationToken ct = default)
            => Task.FromResult<UserSummary?>(new UserSummary(userId, "user@pmai.local", "Nguyễn Văn A"));
    }

}
