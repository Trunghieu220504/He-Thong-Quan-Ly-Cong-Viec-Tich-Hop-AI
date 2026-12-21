using Infrastructure.Persistence.Outbox;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using RiskAI.Application.Scanning;
using RiskAI.Contracts;
using RiskAI.Domain;

namespace RiskAI.Infrastructure.Persistence;

public sealed class TaskRiskStore(IDbContextFactory<RiskAiDbContext> contexts, TimeProvider clock)
    : IRiskAssessmentWriter, IRiskAlertState, IRiskReportReadApi
{
    private const int MaxAttempts = 3;

    public async Task<IReadOnlyList<RecordedTaskRisk>> ReadRecordedProjectRisksAsync(Guid projectId, CancellationToken ct = default)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.TaskRiskStates.AsNoTracking().Where(row => row.ProjectId == projectId)
            .Select(row => new { row.TaskId, row.TaskVersion, row.AsOfUtc, row.Level }).ToListAsync(ct);
        return rows.ConvertAll(row => new RecordedTaskRisk(row.TaskId, row.TaskVersion, row.AsOfUtc,
            row.Level.ToString().ToLowerInvariant()));
    }

    public async Task<bool> IsCurrentHighAlertAsync(
        Guid projectId, Guid taskId, int taskVersion, DateTimeOffset alertedAtUtc, CancellationToken ct = default)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.TaskRiskStates.AsNoTracking().AnyAsync(state =>
            state.TaskId == taskId && state.ProjectId == projectId && state.Level == RiskLevel.High
            && state.TaskVersion == taskVersion && state.LastAlertAtUtc == alertedAtUtc, ct);
    }

    public async Task<RiskAssessmentChange> SaveAsync(RiskAssessment assessment, TimeSpan alertCooldown,
        CancellationToken cancellationToken = default)
    {
        // PostgreSQL timestamps have microsecond precision. Compare retries at the same precision as stored values.
        var asOf = assessment.AsOfUtc.ToUniversalTime();
        assessment = assessment with { AsOfUtc = asOf.AddTicks(-(asOf.Ticks % TimeSpan.TicksPerMicrosecond)) };

        for (var attempt = 1; ; attempt++)
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken);
            var state = await db.TaskRiskStates.FindAsync([assessment.TaskId], cancellationToken);
            if (state is null)
            {
                state = new TaskRiskState(assessment.TaskId);
                db.TaskRiskStates.Add(state);
            }

            var change = state.Record(assessment, alertCooldown);
            if (change == RiskAssessmentChange.Stale)
                return change;

            if (change == RiskAssessmentChange.AlertQueued)
            {
                var occurredAt = clock.GetUtcNow().UtcDateTime;
                var alert = new TaskHighRiskIntegrationEvent(Guid.NewGuid(), occurredAt, state.TaskId,
                    state.ProjectId, state.TaskVersion, assessment.DueAtUtc.ToUniversalTime(), assessment.AssigneeId,
                    state.AsOfUtc, state.ModelVersion);
                db.OutboxMessages.Add(OutboxMessage.Create(alert, occurredAt));
            }

            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return change;
            }
            catch (DbUpdateException ex) when (attempt < MaxAttempts && IsConcurrentWrite(ex))
            {
                // Reload the committed state and re-evaluate the transition before attempting another write.
            }
        }
    }

    private static bool IsConcurrentWrite(DbUpdateException exception) =>
        exception is DbUpdateConcurrencyException || exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: RiskAiDbContext.RiskStatePrimaryKey,
        };
}
