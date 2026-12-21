using System.Net.Mail;
using Identity.Application.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Identity.Infrastructure.Email;

internal sealed class SmtpPasswordResetEmailSender(
    IConfiguration configuration,
    IUserRepository users,
    ILogger<SmtpPasswordResetEmailSender> logger) : IPasswordResetEmailSender
{
    public async Task SendAsync(Guid userId, string token, CancellationToken cancellationToken = default)
    {
        try
        {
            var user = await users.GetByIdAsync(userId, cancellationToken);
            if (user is null) return;

            if (!int.TryParse(configuration["Smtp:TimeoutSeconds"] ?? "5", out var timeoutSeconds) || timeoutSeconds <= 0)
                throw new InvalidOperationException("Smtp:TimeoutSeconds must be positive.");

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

            var host = configuration["Smtp:Host"] ?? "localhost";
            var port = int.TryParse(configuration["Smtp:Port"], out var configuredPort) ? configuredPort : 1025;
            var from = configuration["Smtp:From"] ?? "noreply@pmai.local";
            var resetBaseUrl = configuration["Identity:PasswordResetUrl"] ?? "http://localhost:3000/reset-password";
            var resetUrl = $"{resetBaseUrl}?token={Uri.EscapeDataString(token)}&email={Uri.EscapeDataString(user.Email.Value)}";

            using var client = new SmtpClient(host, port)
            {
                EnableSsl = false,
                Timeout = checked(timeoutSeconds * 1_000),
                DeliveryMethod = SmtpDeliveryMethod.Network
            };
            using var message = new MailMessage(from, user.Email.Value)
            {
                Subject = "[PMAI] Đặt lại mật khẩu",
                Body = $"Xin chào {user.DisplayName},\n\nMở liên kết sau để đặt lại mật khẩu (chỉ dùng một lần):\n{resetUrl}"
            };
            await client.SendMailAsync(message, timeout.Token);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Password reset email could not be sent for UserId {UserId}.", userId);
        }
    }
}
