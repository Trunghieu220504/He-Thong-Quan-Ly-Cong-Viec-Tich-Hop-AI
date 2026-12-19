using System.Text.Json;
using EventBus;
using Infrastructure.Persistence.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using RiskAI.Application.Scanning;
using RiskAI.Contracts;
using RiskAI.Domain;
using RiskAI.Infrastructure.Persistence;

namespace RiskAI.Infrastructure.Scanning;

public sealed class RiskOutboxDispatcher(IDbContextFactory<RiskAiDbContext> contexts, IRiskScanTasks tasks,
    IStrictIntegrationEventBus bus, IEnumerable<IIntegrationEventHandler<TaskHighRiskIntegrationEvent>> handlers,
    TimeProvider clock, ILogger<RiskOutboxDispatcher> logger)
{
    private static readonly string EventType = typeof(TaskHighRiskIntegrationEvent).FullName!;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(1);
    private const int MaxAttempts = 10;

    public async Task DispatchAsync(int batchSize, CancellationToken cancellationToken)
    {
        // Leave alerts pending while the notification consumer is absent.
        if (!handlers.Any()) return;

        var due = clock.GetUtcNow().UtcDateTime - RetryDelay;
        List<Guid> pending;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken))
            pending = await db.OutboxMessages.AsNoTracking()
                .Where(x => x.EventType == EventType && x.ProcessedAtUtc == null && x.FailedAttempts < MaxAttempts
                    && (x.LastAttemptAtUtc ?? x.OccurredAtUtc) <= due)
                .OrderBy(x => x.OccurredAtUtc).ThenBy(x => x.Id)
                .Select(x => x.Id).Take(batchSize).ToListAsync(cancellationToken);

        foreach (var id in pending)
            await DispatchOneAsync(id, cancellationToken);
    }

    private async Task DispatchOneAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        var message = await db.OutboxMessages.FindAsync([id], cancellationToken);
        if (message is null || message.ProcessedAtUtc is not null) return;

        try
        {
            var alert = JsonSerializer.Deserialize<TaskHighRiskIntegrationEvent>(message.Payload, OutboxMessage.JsonOptions)
                ?? throw new InvalidOperationException("High-risk outbox payload is empty.");

            var current = await tasks.GetCurrentAsync(alert.TaskId, cancellationToken);
            var state = await db.TaskRiskStates.AsNoTracking().SingleOrDefaultAsync(x => x.TaskId == alert.TaskId, cancellationToken);
            if (current is { IsEligible: true } && current.TaskVersion == alert.TaskVersion
                && current.ProjectId == alert.ProjectId && current.DueAtUtc == alert.DueAtUtc
                && current.AssigneeId == alert.AssigneeId && state is { Level: RiskLevel.High }
                && state.LastAlertAtUtc == alert.AsOfUtc && state.TaskVersion == alert.TaskVersion)
                await bus.PublishAsync(alert, cancellationToken);

            // A stale alert is consumed, but never delivered. Subscribers also revalidate at receipt.
            message.MarkProcessed(clock.GetUtcNow().UtcDateTime);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            message.RecordFailure(clock.GetUtcNow().UtcDateTime, exception);
            logger.LogWarning(exception, "High-risk outbox message {MessageId} failed (attempt {Attempt}/{MaxAttempts}).",
                message.Id, message.FailedAttempts, MaxAttempts);
        }

        await db.SaveChangesAsync(cancellationToken);
    }
}
