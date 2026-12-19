namespace Identity.Application.Abstractions;

public interface IPasswordResetEmailSender
{
    Task SendAsync(Guid userId, string token, CancellationToken cancellationToken = default);
}
