using System.Net.Mail;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Notifications.Application.Abstractions;
using Notifications.Application.EventHandlers;
using Notifications.Contracts;
using Notifications.Domain.Entities;
using Notifications.Infrastructure.Persistence;
using Projects.Contracts;
using TaskManagement.Contracts;

namespace Notifications.Infrastructure.Delivery;

public sealed class NotificationDeliveryOptions
{
    public const string SectionName = "NotificationDelivery";
    public bool Enabled { get; set; } = true;
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(2);
    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(10);
    public TimeSpan InitialRetryDelay { get; set; } = TimeSpan.FromSeconds(15);
    public int MaxAttempts { get; set; } = 8;
    public int BatchSize { get; set; } = 32;
}

public sealed class NotificationDeliveryWorker(
    IServiceScopeFactory scopes,
    IOptions<NotificationDeliveryOptions> options,
    TimeProvider clock,
    ILogger<NotificationDeliveryWorker> logger) : BackgroundService
{
    private readonly NotificationDeliveryOptions _settings = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_settings.Enabled) return;
        using var timer = new PeriodicTimer(_settings.PollInterval, clock);
        try
        {
            do
            {
                try
                {
                    await ProcessPendingAsync(stoppingToken);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning(ex, "Không thể quét các thông báo đang chờ gửi.");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Leases expire if the host stops before recording a result.
        }
    }

    public Task ProcessPendingAsync(CancellationToken cancellationToken = default) =>
        Task.WhenAll(ProcessChannelAsync(NotificationChannel.SignalR, cancellationToken),
            ProcessChannelAsync(NotificationChannel.Email, cancellationToken));

    private async Task ProcessChannelAsync(NotificationChannel channel, CancellationToken cancellationToken)
    {
        await using var lookup = scopes.CreateAsyncScope();
        var db = lookup.ServiceProvider.GetRequiredService<NotificationsDbContext>();
        var ids = await Ready(db, clock.GetUtcNow().UtcDateTime)
            .Where(d => d.Channel == channel)
            .OrderBy(d => d.NextAttemptAtUtc)
            .ThenBy(d => d.Id)
            .Select(d => d.Id)
            .Take(_settings.BatchSize)
            .ToListAsync(cancellationToken);

        foreach (var id in ids)
        {
            try
            {
                await DeliverAsync(id, cancellationToken);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Không thể cập nhật lần gửi thông báo {DeliveryId}.", id);
            }
        }
    }

    private async Task DeliverAsync(Guid id, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<NotificationsDbContext>();
        var now = clock.GetUtcNow().UtcDateTime;
        var lease = Guid.NewGuid();
        var expires = now + _settings.AttemptTimeout + TimeSpan.FromSeconds(15);
        var claimed = await Ready(db, now).Where(d => d.Id == id).ExecuteUpdateAsync(update => update
            .SetProperty(d => d.LeaseId, (Guid?)lease)
            .SetProperty(d => d.LeaseUntilUtc, (DateTime?)expires), ct);
        if (claimed == 0) return;

        var delivery = await db.Deliveries.Include(d => d.Notification)
            .SingleAsync(d => d.Id == id && d.LeaseId == lease, ct);
        var notice = delivery.Notification;
        using var timeout = new CancellationTokenSource(_settings.AttemptTimeout, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        try
        {
            var projects = services.GetRequiredService<IProjectsModuleApi>();
            var active = await projects.IsProjectActiveAsync(notice.ProjectId, linked.Token);
            var role = active ? await projects.GetMemberRoleAsync(notice.ProjectId, notice.UserId, linked.Token) : null;
            if (role is null || !await services.GetRequiredService<HighRiskNotificationPolicy>().MayDeliverAsync(notice, role, linked.Token))
            {
                delivery.Fail(clock.GetUtcNow().UtcDateTime, "Dự án đã đóng hoặc người nhận không còn quyền truy cập.",
                    _settings.MaxAttempts, TimeSpan.Zero, permanent: true);
            }
            else if (notice.Type == NotificationTypes.TaskDueSoon &&
                !await IsCurrentDeadlineAsync(services.GetRequiredService<ITaskModuleApi>(), notice, linked.Token))
            {
                delivery.Fail(clock.GetUtcNow().UtcDateTime, "The task deadline or assignee has changed.",
                    _settings.MaxAttempts, TimeSpan.Zero, permanent: true);
            }
            else
            {
                await SendAsync(services, delivery, notice, linked.Token);
                linked.Token.ThrowIfCancellationRequested();
                delivery.Complete(clock.GetUtcNow().UtcDateTime);
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            var permanent = ex is PermanentEmailDeliveryException
                || (ex is SmtpException smtp && (int)smtp.StatusCode is >= 500 and < 600);
            var delay = TimeSpan.FromSeconds(Math.Min(TimeSpan.FromHours(1).TotalSeconds,
                _settings.InitialRetryDelay.TotalSeconds * Math.Pow(2, Math.Min(delivery.FailedAttempts, 12))));
            var error = ex is SmtpException failedSmtp ? $"SMTP: {failedSmtp.StatusCode}" : ex.GetType().Name;
            delivery.Fail(clock.GetUtcNow().UtcDateTime, error, _settings.MaxAttempts, delay, permanent);
            logger.LogWarning("Kênh {Channel} lỗi lần {Attempts} cho công việc gửi {DeliveryId} ({Error}).",
                delivery.Channel, delivery.FailedAttempts, delivery.Id, error);
        }
        await db.SaveChangesAsync(ct);
    }

    private async Task<bool> IsCurrentDeadlineAsync(ITaskModuleApi tasks, Notification notice, CancellationToken ct)
    {
        if (notice.TaskDueDateUtc is not { } due || due < clock.GetUtcNow().UtcDateTime)
            return false;

        var task = await tasks.GetTaskAsync(notice.TaskId, ct);
        return task is not null && task.ProjectId == notice.ProjectId &&
            task.AssigneeId == notice.UserId && task.Status != ProjectTaskStatus.Done && task.DueDate == due;
    }

    private static IQueryable<NotificationDelivery> Ready(NotificationsDbContext db, DateTime utcNow) =>
        db.Deliveries.Where(d => d.CompletedAtUtc == null && d.AbandonedAtUtc == null
            && d.NextAttemptAtUtc <= utcNow && (d.LeaseUntilUtc == null || d.LeaseUntilUtc <= utcNow));

    private static Task SendAsync(IServiceProvider services, NotificationDelivery delivery, Notification notice, CancellationToken ct) =>
        delivery.Channel switch
        {
            NotificationChannel.SignalR => services.GetRequiredService<INotificationRealtimePusher>()
                .PushToUserAsync(notice.UserId, new NotificationDto(notice.Id, notice.Type, notice.Title, notice.Message,
                    notice.TaskId, notice.ProjectId, notice.IsRead, notice.CreatedAt), ct),
            NotificationChannel.Email => services.GetRequiredService<INotificationEmailSender>()
                .SendAsync(notice.UserId, $"[PMAI] {notice.Title}", notice.Message, ct),
            _ => throw new InvalidOperationException($"Unknown delivery channel {delivery.Channel}.")
        };
}
