using Identity.Application.Abstractions;
using Identity.Contracts;
using Identity.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using SharedKernel;
using EmailAddress = Identity.Domain.ValueObjects.Email;

namespace Identity.Infrastructure;

internal sealed class IdentityModuleApi(IUserRepository users, IdentityDbContext db) : IIdentityModuleApi
{
    public async Task<bool> UserExistsAsync(Guid userId, CancellationToken cancellationToken = default) =>
        await users.GetByIdAsync(userId, cancellationToken) is not null;

    public async Task<Guid?> FindUserIdByEmailAsync(string email, CancellationToken cancellationToken = default)
    {
        EmailAddress normalized;
        try { normalized = EmailAddress.Create(email); }
        catch (DomainException) { return null; }
        return (await users.GetByEmailAsync(normalized, cancellationToken))?.Id;
    }

    public async Task<IReadOnlyDictionary<Guid, UserSummary>> GetUserSummariesAsync(
        IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default)
    {
        if (ids.Count == 0)
            return new Dictionary<Guid, UserSummary>();

        var uniqueIds = ids.Distinct().ToArray();
        return await db.Users.AsNoTracking()
            .Where(user => uniqueIds.Contains(user.Id))
            .Select(user => new { user.Id, user.Email, user.DisplayName })
            .ToDictionaryAsync(user => user.Id,
                user => new UserSummary(user.Id, user.Email.Value, user.DisplayName), cancellationToken);
    }

    public async Task<UserSummary?> GetUserSummaryAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var user = await users.GetByIdAsync(userId, cancellationToken);
        return user is null ? null : new UserSummary(user.Id, user.Email.Value, user.DisplayName);
    }
}
