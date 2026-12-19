using System.Data.Common;
using System.Text.Json;
using EventBus;
using Infrastructure.Persistence.Outbox;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using RiskAI.Application.Scanning;
using RiskAI.Contracts;
using RiskAI.Domain;
using RiskAI.Infrastructure.Persistence;
using RiskAI.Infrastructure.Scanning;
using SharedKernel;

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

    [Fact]
    public async Task RetriesHighRiskDeliveryAndDiscardsAlertAfterTaskVersionChanges()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var factory = CreateFactory(connection);
        await using var verifier = factory.CreateDbContext();
        await verifier.Database.EnsureCreatedAsync();

        var assessment = Assessment(RiskLevel.High);
        var clock = new TestClock { Now = assessment.AsOfUtc };
        var store = new TaskRiskStore(factory, clock);
        await store.SaveAsync(assessment, TimeSpan.Zero);
        var current = new CurrentTask(new RiskScanTask(assessment.TaskId, assessment.ProjectId, assessment.TaskVersion,
            assessment.DueAtUtc, assessment.AssigneeId, 8, 0, true));
        var bus = new TestBus { Fail = true };
        var dispatcher = new RiskOutboxDispatcher(factory, current, bus, [bus], clock,
            NullLogger<RiskOutboxDispatcher>.Instance);

        clock.Now = clock.Now.AddMinutes(1);
        await dispatcher.DispatchAsync(10, CancellationToken.None);
        var failed = await verifier.Set<OutboxMessage>().AsNoTracking().SingleAsync();
        Assert.Equal(1, failed.FailedAttempts);
        Assert.Null(failed.ProcessedAtUtc);

        bus.Fail = false;
        clock.Now = clock.Now.AddMinutes(1);
        await dispatcher.DispatchAsync(10, CancellationToken.None);
        var delivered = await verifier.Set<OutboxMessage>().AsNoTracking().SingleAsync();
        Assert.NotNull(delivered.ProcessedAtUtc);
        Assert.Equal(bus.Attempts[0], bus.Attempts[1]);

        await store.SaveAsync(assessment with { Level = RiskLevel.Low, AsOfUtc = clock.Now }, TimeSpan.Zero);
        clock.Now = clock.Now.AddMinutes(1);
        await store.SaveAsync(assessment with { AsOfUtc = clock.Now }, TimeSpan.Zero);
        clock.Now = clock.Now.AddMinutes(1);
        current.Value = current.Value with { TaskVersion = 2 };
        await dispatcher.DispatchAsync(10, CancellationToken.None);

        Assert.Equal(2, bus.Attempts.Count);
        Assert.Equal(2, await verifier.Set<OutboxMessage>().CountAsync(x => x.ProcessedAtUtc != null));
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

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class CurrentTask(RiskScanTask value) : IRiskScanTasks
    {
        public RiskScanTask Value { get; set; } = value;
        public Task<RiskScanPage> ReadPageAsync(string? cursor, int limit, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<RiskScanTask?> GetCurrentAsync(Guid taskId, CancellationToken cancellationToken) =>
            Task.FromResult<RiskScanTask?>(Value.TaskId == taskId ? Value : null);
    }

    private sealed class TestBus : IStrictIntegrationEventBus, IIntegrationEventHandler<TaskHighRiskIntegrationEvent>
    {
        public List<Guid> Attempts { get; } = [];
        public bool Fail { get; set; }

        public Task PublishAsync<TEvent>(TEvent @event, CancellationToken cancellationToken = default)
            where TEvent : IIntegrationEvent => Handle(Assert.IsType<TaskHighRiskIntegrationEvent>(@event), cancellationToken);

        public Task Handle(TaskHighRiskIntegrationEvent @event, CancellationToken cancellationToken)
        {
            Attempts.Add(@event.EventId);
            return Fail ? Task.FromException(new InvalidOperationException("Subscriber is unavailable.")) : Task.CompletedTask;
        }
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
