using Identity.Application.Abstractions;
using Identity.Domain;
using Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Identity.Infrastructure.Persistence;

public sealed class IdentityDbContext : BaseDbContext, IIdentityUnitOfWork
{
    public const string Schema = "identity";
    private const string UniqueViolation = PostgresErrorCodes.UniqueViolation;

    public IdentityDbContext(DbContextOptions<IdentityDbContext> options) : base(options) { }

    public DbSet<User> Users => Set<User>();
    public DbSet<RefreshSession> RefreshSessions => Set<RefreshSession>();
    public DbSet<PasswordResetToken> PasswordResetTokens => Set<PasswordResetToken>();

    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await base.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex) when (
            ex.Entries.Count == 1 && ex.Entries[0].Entity is RefreshSession)
        {
            throw new RefreshSessionConcurrencyException(ex);
        }
        catch (DbUpdateConcurrencyException ex) when (
            ex.Entries.Count == 1 && ex.Entries[0].Entity is PasswordResetToken)
        {
            throw new PasswordResetTokenConcurrencyException(ex);
        }
        catch (DbUpdateException ex) when (
            ex.InnerException is PostgresException { SqlState: UniqueViolation, ConstraintName: "IX_users_Email" })
        {
            throw new DuplicateEmailException(ex);
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(IdentityDbContext).Assembly);
    }
}
