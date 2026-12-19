using System.Data.Common;
using System.Text.Json;
using Infrastructure.Persistence.Outbox;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using RiskAI.Contracts;
using RiskAI.Domain;
using RiskAI.Infrastructure.Persistence;

namespace Api.Tests;

public sealed class RiskStatePersistenceTests
{
    [Fact]
    public async Task StoresRiskAndOneOutboxEventAcrossStoreRestarts()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var factory = CreateFactory(connection);
        await using var verifier = factory.CreateDbContext();
        await verifier.Database.EnsureCreatedAsync();

        var assessment = Assessment(RiskLevel.High);
        var firstStore = new TaskRiskStore(factory, TimeProvider.System);
        Assert.Equal(RiskAssessmentChange.AlertQueued, await firstStore.SaveAsync(assessment, TimeSpan.Zero));

        var restarted = new TaskRiskStore(factory, TimeProvider.System);
        Assert.Equal(RiskAssessmentChange.Stale, await restarted.SaveAsync(assessment, TimeSpan.Zero));
        Assert.Equal(RiskAssessmentChange.Recorded, await restarted.SaveAsync(assessment with
        {
            TaskVersion = 2,
            AsOfUtc = assessment.AsOfUtc.AddMinutes(10),
        }, TimeSpan.Zero));

        var state = await verifier.Set<TaskRiskState>().SingleAsync();
        Assert.Equal(2, state.TaskVersion);
        Assert.Equal(assessment.ModelVersion, state.ModelVersion);
        var outbox = await verifier.Set<OutboxMessage>().SingleAsync();
        Assert.Null(outbox.ProcessedAtUtc);
        var alert = JsonSerializer.Deserialize<TaskHighRiskIntegrationEvent>(outbox.Payload, OutboxMessage.JsonOptions)!;
        Assert.Equal(assessment.TaskId, alert.TaskId);
        Assert.Equal(assessment.TaskVersion, alert.TaskVersion);
        Assert.Equal(assessment.AsOfUtc, alert.AsOfUtc);
    }

    [Fact]
    public async Task KeepsPreviousRiskWhenTheOutboxInsertFails()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var interceptor = new FailOutboxInsert();
        var factory = CreateFactory(connection, interceptor);
        await using var verifier = factory.CreateDbContext();
        await verifier.Database.EnsureCreatedAsync();

        var first = Assessment(RiskLevel.Low);
        var store = new TaskRiskStore(factory, TimeProvider.System);
        Assert.Equal(RiskAssessmentChange.Recorded, await store.SaveAsync(first, TimeSpan.Zero));

        var high = first with { Level = RiskLevel.High, AsOfUtc = first.AsOfUtc.AddMinutes(1) };
        await Assert.ThrowsAsync<DbUpdateException>(() => store.SaveAsync(high, TimeSpan.Zero));

        Assert.Equal(RiskLevel.Low, (await verifier.Set<TaskRiskState>().SingleAsync()).Level);
        Assert.Empty(await verifier.Set<OutboxMessage>().ToListAsync());
    }

    private static RiskAssessment Assessment(RiskLevel level)
    {
        var asOf = new DateTimeOffset(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);
        return new RiskAssessment(Guid.NewGuid(), Guid.NewGuid(), 1, asOf.AddDays(1), null, asOf, level, "v1");
    }

    private static RiskContextFactory CreateFactory(SqliteConnection connection, params IInterceptor[] interceptors) =>
        new(new DbContextOptionsBuilder<RiskAiDbContext>().UseSqlite(connection).AddInterceptors(interceptors).Options);

    private sealed class RiskContextFactory(DbContextOptions<RiskAiDbContext> options) : IDbContextFactory<RiskAiDbContext>
    {
        public RiskAiDbContext CreateDbContext() => new(options);
    }

    private sealed class FailOutboxInsert : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("INSERT INTO \"outbox_messages\"", StringComparison.Ordinal))
                throw new InvalidOperationException("Simulated outbox insert failure.");
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
