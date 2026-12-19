using Infrastructure.Persistence.Outbox;
using Microsoft.EntityFrameworkCore;
using RiskAI.Domain;

namespace RiskAI.Infrastructure.Persistence;

public sealed class RiskAiDbContext(DbContextOptions<RiskAiDbContext> options) : DbContext(options)
{
    public const string Schema = "risk_ai";
    internal const string RiskStatePrimaryKey = "PK_task_risk_states";

    internal DbSet<TaskRiskState> TaskRiskStates => Set<TaskRiskState>();
    internal DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        builder.HasDefaultSchema(Schema);
        builder.ApplyConfiguration(new OutboxMessageConfiguration());

        var risk = builder.Entity<TaskRiskState>();
        risk.ToTable("task_risk_states");
        risk.HasKey(x => x.TaskId).HasName(RiskStatePrimaryKey);
        risk.Property(x => x.TaskId).ValueGeneratedNever();
        risk.Property(x => x.Level).HasConversion<string>().HasMaxLength(8);
        risk.Property(x => x.ModelVersion).HasMaxLength(TaskRiskState.ModelVersionMaxLength);
        risk.Property(x => x.Revision).IsConcurrencyToken();
    }
}
