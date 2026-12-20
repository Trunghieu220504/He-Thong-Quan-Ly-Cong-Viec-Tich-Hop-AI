namespace TaskManagement.Contracts;

public interface ITaskRiskSnapshotApi
{
    Task<IReadOnlyList<TaskSummary>> ReadCandidatesAsync(
        Guid? afterTaskId, DateTime utcNow, int limit, CancellationToken cancellationToken = default);
}
