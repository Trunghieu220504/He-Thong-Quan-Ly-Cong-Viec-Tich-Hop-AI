using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using RiskAI.Infrastructure.Persistence;

namespace RiskAI.Tests;

public sealed class RiskAiDesignTimeTests
{
    [Fact]
    public void Factory_creates_model_without_starting_host_and_has_no_pending_migration()
    {
        using var context = new RiskAiDbContextFactory().CreateDbContext([]);
        Assert.Equal(RiskAiDbContext.Schema, context.Model.GetDefaultSchema());
        var relational = context.GetService<IDbContextOptions>().Extensions
            .OfType<RelationalOptionsExtension>().Single();
        Assert.Equal(RiskAiDbContext.Schema, relational.MigrationsHistoryTableSchema);
        Assert.False(context.Database.HasPendingModelChanges());
    }
}
