using SharedKernel;

namespace RiskAI.Contracts;

/// <summary>A transition to high risk. Consumers should recheck the task version and use EventId for deduplication.</summary>
public sealed record TaskHighRiskIntegrationEvent(
    Guid EventId,
    DateTime OccurredAtUtc,
    Guid TaskId,
    Guid ProjectId,
    int TaskVersion,
    DateTimeOffset DueAtUtc,
    Guid? AssigneeId,
    DateTimeOffset AsOfUtc,
    string ModelVersion) : IIntegrationEvent;
