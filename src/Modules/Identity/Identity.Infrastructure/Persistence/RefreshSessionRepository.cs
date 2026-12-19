using Identity.Application.Abstractions;
using Identity.Domain;
using Microsoft.EntityFrameworkCore;

namespace Identity.Infrastructure.Persistence;

internal sealed class RefreshSessionRepository(IdentityDbContext db) : IRefreshSessionRepository
{
    public Task<RefreshSession?> GetByTokenHashAsync(string tokenHash, CancellationToken cancellationToken = default) =>
        db.RefreshSessions.FirstOrDefaultAsync(x => x.TokenHash == tokenHash, cancellationToken);

    public void Add(RefreshSession session) => db.RefreshSessions.Add(session);

    public async Task RevokeAllForUserAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var sessions = await db.RefreshSessions
            .Where(x => x.UserId == userId && x.RevokedAtUtc == null)
            .ToListAsync(cancellationToken);
        foreach (var session in sessions) session.Revoke();
    }
}
