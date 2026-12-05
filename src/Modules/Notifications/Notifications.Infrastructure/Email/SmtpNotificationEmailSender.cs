using System.Net.Mail;
using Identity.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Notifications.Application.Abstractions;

namespace Notifications.Infrastructure.Email;

public sealed class SmtpNotificationEmailSender(
    IConfiguration configuration,
    IIdentityModuleApi identityApi,
    ILogger<SmtpNotificationEmailSender> logger) : INotificationEmailSender
{
    public Task SendTaskAssignedEmailAsync(
        Guid recipientUserId,
        string taskTitle,
        string assignedByDisplayName,
        Guid projectId,
        Guid taskId,
        CancellationToken ct = default) =>
        SendAsync(recipientUserId,
            $"[PMAI] Bạn được giao công việc: {taskTitle}",
            $"{assignedByDisplayName} đã giao công việc \"{taskTitle}\" cho bạn.", ct);

    public Task SendTaskDueSoonEmailAsync(
        Guid recipientUserId, string taskTitle, DateTime dueDateUtc, CancellationToken ct = default) =>
        SendAsync(recipientUserId,
            $"[PMAI] Công việc sắp đến hạn: {taskTitle}",
            $"Công việc \"{taskTitle}\" sẽ đến hạn lúc {dueDateUtc:HH:mm dd/MM/yyyy} UTC.", ct);

    private async Task SendAsync(Guid recipientUserId, string subject, string body, CancellationToken ct)
    {
        try
        {
            if (!int.TryParse(configuration["Smtp:TimeoutSeconds"] ?? "5", out var timeoutSeconds)
                || timeoutSeconds <= 0)
                throw new InvalidOperationException("Smtp:TimeoutSeconds must be positive.");

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

            var recipient = await identityApi.GetUserSummaryAsync(recipientUserId, timeout.Token);
            if (recipient is null || string.IsNullOrWhiteSpace(recipient.Email))
                return;

            var smtpHost = configuration["Smtp:Host"] ?? "localhost";
            var smtpPort = int.TryParse(configuration["Smtp:Port"], out var port) ? port : 1025;
            var fromAddress = configuration["Smtp:From"] ?? "noreply@pmai.local";

            using var client = new SmtpClient(smtpHost, smtpPort)
            {
                EnableSsl = false,
                Timeout = checked(timeoutSeconds * 1_000),
                DeliveryMethod = SmtpDeliveryMethod.Network
            };

            using var message = new MailMessage(fromAddress, recipient.Email)
            {
                Subject = subject,
                Body = $"Xin chào {recipient.DisplayName},\n\n{body}"
            };

            await client.SendMailAsync(message, timeout.Token);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Gửi email thông báo qua MailHog thất bại cho UserId {UserId}.", recipientUserId);
        }
    }
}
