using System.Net.Mail;
using Identity.Contracts;
using Microsoft.Extensions.Configuration;
using Notifications.Application.Abstractions;

namespace Notifications.Infrastructure.Email;

public sealed class SmtpNotificationEmailSender(
    IConfiguration configuration,
    IIdentityModuleApi identityApi) : INotificationEmailSender
{
    public async Task SendAsync(Guid recipientUserId, string subject, string body, CancellationToken ct = default)
    {
        if (!int.TryParse(configuration["Smtp:TimeoutSeconds"] ?? "5", out var timeoutSeconds)
            || timeoutSeconds is < 1 or > 60)
            throw new InvalidOperationException("Smtp:TimeoutSeconds must be between 1 and 60.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        var recipient = await identityApi.GetUserSummaryAsync(recipientUserId, timeout.Token);
        if (recipient is null || !MailAddress.TryCreate(recipient.Email, out var address))
            throw new PermanentEmailDeliveryException("Người nhận không có email hợp lệ.");

        var smtpHost = configuration["Smtp:Host"] ?? "localhost";
        var smtpPort = int.TryParse(configuration["Smtp:Port"], out var port) ? port : 1025;
        var fromAddress = configuration["Smtp:From"] ?? "noreply@pmai.local";
        using var client = new SmtpClient(smtpHost, smtpPort)
        {
            EnableSsl = false,
            Timeout = timeoutSeconds * 1000,
            DeliveryMethod = SmtpDeliveryMethod.Network
        };
        using var message = new MailMessage(new MailAddress(fromAddress), address)
        {
            Subject = subject,
            Body = $"Xin chào {recipient.DisplayName},\n\n{body}"
        };
        await client.SendMailAsync(message, timeout.Token);
    }
}
