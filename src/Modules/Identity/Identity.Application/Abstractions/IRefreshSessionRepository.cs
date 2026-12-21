using Identity.Domain;

namespace Identity.Application.Abstractions;

public interface IRefreshSessionRepository
{
    Task<RefreshSession?> GetByTokenHashAsync(string tokenHash, CancellationToken cancellationToken = default);
    void Add(RefreshSession session);
    Task RevokeAllForUserAsync(Guid userId, CancellationToken cancellationToken = default);
}
