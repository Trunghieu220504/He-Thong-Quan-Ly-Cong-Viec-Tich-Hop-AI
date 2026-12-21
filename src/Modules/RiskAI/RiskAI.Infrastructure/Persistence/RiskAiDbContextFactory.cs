using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace RiskAI.Infrastructure.Persistence;

internal sealed class RiskAiDbContextFactory : IDesignTimeDbContextFactory<RiskAiDbContext>
{
    public RiskAiDbContext CreateDbContext(string[] args)
    {
        // Model inspection does not connect to a database or start the API host.
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Default")
            ?? "Host=localhost;Database=pmai;Username=pmai";
        var options = new DbContextOptionsBuilder<RiskAiDbContext>()
            .UseNpgsql(connectionString, postgres =>
                postgres.MigrationsHistoryTable("__EFMigrationsHistory", RiskAiDbContext.Schema))
            .Options;
        return new RiskAiDbContext(options);
    }
}
