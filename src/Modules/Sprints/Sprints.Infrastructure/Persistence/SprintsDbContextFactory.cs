using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Sprints.Infrastructure.Persistence;

internal sealed class SprintsDbContextFactory : IDesignTimeDbContextFactory<SprintsDbContext>
{
    public SprintsDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Default");
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("Set ConnectionStrings__Default before running dotnet ef.");

        var options = new DbContextOptionsBuilder<SprintsDbContext>()
            .UseNpgsql(
                connectionString,
                postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", SprintsDbContext.Schema))
            .Options;

        return new SprintsDbContext(options);
    }
}
