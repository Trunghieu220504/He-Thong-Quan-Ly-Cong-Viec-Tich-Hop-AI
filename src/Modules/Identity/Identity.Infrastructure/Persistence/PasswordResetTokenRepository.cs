using Identity.Application.Abstractions;
using Identity.Domain;
using Microsoft.EntityFrameworkCore;

namespace Identity.Infrastructure.Persistence;

internal sealed class PasswordResetTokenRepository(IdentityDbContext db) : IPasswordResetTokenRepository
{
    public Task<PasswordResetToken?> GetByTokenHashAsync(string tokenHash, CancellationToken cancellationToken = default) =>
        db.PasswordResetTokens.FirstOrDefaultAsync(x => x.TokenHash == tokenHash, cancellationToken);

    public void Add(PasswordResetToken token) => db.PasswordResetTokens.Add(token);

    public async Task InvalidateActiveForUserAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var tokens = await db.PasswordResetTokens
            .Where(x => x.UserId == userId && x.UsedAtUtc == null)
            .ToListAsync(cancellationToken);
        foreach (var token in tokens) token.MarkUsed();
    }
}
