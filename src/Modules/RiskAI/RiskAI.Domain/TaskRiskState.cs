namespace RiskAI.Domain;

public enum RiskLevel
{
    Low,
    Medium,
    High,
}

public sealed record RiskAssessment(
    Guid TaskId,
    Guid ProjectId,
    int TaskVersion,
    DateTimeOffset DueAtUtc,
    Guid? AssigneeId,
    DateTimeOffset AsOfUtc,
    RiskLevel Level,
    string ModelVersion);

public enum RiskAssessmentChange
{
    Stale,
    Recorded,
    AlertQueued,
}

public sealed class TaskRiskState(Guid taskId)
{
    public const int ModelVersionMaxLength = 200;

    public Guid TaskId { get; private set; } = taskId;
    public Guid ProjectId { get; private set; }
    public int TaskVersion { get; private set; }
    public DateTimeOffset AsOfUtc { get; private set; }
    public RiskLevel Level { get; private set; }
    public string ModelVersion { get; private set; } = string.Empty;
    public DateTimeOffset? LastAlertAtUtc { get; private set; }
    public long Revision { get; private set; }

    public RiskAssessmentChange Record(RiskAssessment assessment, TimeSpan alertCooldown)
    {
        if (assessment.TaskId != TaskId || assessment.TaskVersion <= 0 || !Enum.IsDefined(assessment.Level)
            || string.IsNullOrWhiteSpace(assessment.ModelVersion) || assessment.ModelVersion.Length > ModelVersionMaxLength)
            throw new ArgumentException("Invalid risk assessment.", nameof(assessment));

        ArgumentOutOfRangeException.ThrowIfLessThan(alertCooldown, TimeSpan.Zero);

        if (assessment.TaskVersion < TaskVersion || assessment.AsOfUtc < AsOfUtc
            || (assessment.TaskVersion == TaskVersion && assessment.AsOfUtc == AsOfUtc))
            return RiskAssessmentChange.Stale;

        var asOf = assessment.AsOfUtc.ToUniversalTime();
        var shouldAlert = assessment.Level == RiskLevel.High && Level != RiskLevel.High
            && (LastAlertAtUtc is null || asOf - LastAlertAtUtc.Value >= alertCooldown);

        ProjectId = assessment.ProjectId;
        TaskVersion = assessment.TaskVersion;
        AsOfUtc = asOf;
        Level = assessment.Level;
        ModelVersion = assessment.ModelVersion;
        Revision++;

        if (!shouldAlert)
            return RiskAssessmentChange.Recorded;

        LastAlertAtUtc = asOf;
        return RiskAssessmentChange.AlertQueued;
    }
}
