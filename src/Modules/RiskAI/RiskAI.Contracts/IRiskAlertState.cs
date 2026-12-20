namespace RiskAI.Contracts;

public interface IRiskAlertState
{
    Task<bool> IsCurrentHighAlertAsync(
        Guid projectId, Guid taskId, int taskVersion, DateTimeOffset alertedAtUtc, CancellationToken ct = default);
}
