namespace Identity.Domain;

public sealed class PasswordResetToken
{
    private PasswordResetToken() { }

    private PasswordResetToken(Guid id, Guid userId, string tokenHash, DateTime expiresAtUtc)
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
    public DateTime? UsedAtUtc { get; private set; }

    public static PasswordResetToken Create(Guid userId, string tokenHash, DateTime expiresAtUtc) =>
        new(Guid.NewGuid(), userId, tokenHash, expiresAtUtc);

    public bool IsUsable(DateTime nowUtc) => UsedAtUtc is null && ExpiresAtUtc > nowUtc;

    public void MarkUsed()
    {
        UsedAtUtc ??= DateTime.UtcNow;
    }
}
