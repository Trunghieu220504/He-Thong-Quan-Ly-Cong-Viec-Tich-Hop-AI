using Identity.Domain;

namespace Identity.Application.Abstractions;

public interface IPasswordResetTokenRepository
{
    Task<PasswordResetToken?> GetByTokenHashAsync(string tokenHash, CancellationToken cancellationToken = default);
    void Add(PasswordResetToken token);
    Task InvalidateActiveForUserAsync(Guid userId, CancellationToken cancellationToken = default);
}
