namespace RiskAI.Contracts;

public sealed record RecordedTaskRisk(Guid TaskId, int TaskVersion, DateTimeOffset AssessedAtUtc, string Level);

public interface IRiskReportReadApi
{
    // The store retains the latest assessment per task. Missing/overwritten assessments remain unavailable.
    Task<IReadOnlyList<RecordedTaskRisk>> ReadRecordedProjectRisksAsync(Guid projectId, CancellationToken ct = default);
}
