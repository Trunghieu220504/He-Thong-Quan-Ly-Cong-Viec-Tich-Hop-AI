namespace Identity.Domain;

public sealed class RefreshSession
{
    private RefreshSession() { }

    private RefreshSession(Guid id, Guid userId, string tokenHash, DateTime expiresAtUtc)
    {
        Id = id;
        UserId = userId;
        TokenHash = tokenHash;
        CreatedAtUtc = DateTime.UtcNow;
        ExpiresAtUtc = expiresAtUtc;
    }

    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }
    public string TokenHash { get; private set; } = string.Empty;
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime ExpiresAtUtc { get; private set; }
    public DateTime? RevokedAtUtc { get; private set; }
    public Guid? ReplacedBySessionId { get; private set; }

    public static RefreshSession Create(Guid userId, string tokenHash, DateTime expiresAtUtc) =>
        new(Guid.NewGuid(), userId, tokenHash, expiresAtUtc);

    public bool IsActive(DateTime nowUtc) => RevokedAtUtc is null && ExpiresAtUtc > nowUtc;

    public void Revoke(Guid? replacedBySessionId = null)
    {
        if (RevokedAtUtc is not null) return;
        RevokedAtUtc = DateTime.UtcNow;
        ReplacedBySessionId = replacedBySessionId;
    }
}
