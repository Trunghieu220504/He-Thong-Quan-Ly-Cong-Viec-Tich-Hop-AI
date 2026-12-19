using RiskAI.Contracts;

namespace RiskAI.Application.Risk;

/// <summary>Response của GET /api/tasks/{taskId}/risk: { taskId, risk, source }.</summary>
public sealed record TaskRiskDto(
    Guid TaskId,
    string Risk,
    string Source,
    IReadOnlyList<RiskFactor>? TopFactors = null,
    string? ModelVersion = null,
    string? DataSource = null,
    DateTimeOffset? PredictedAtUtc = null)
{
    internal static TaskRiskDto FromPrediction(RiskAiResult prediction, string source) =>
        new(prediction.TaskId, prediction.Risk, source, prediction.TopFactors,
            prediction.ModelVersion, prediction.DataSource, prediction.PredictedAtUtc);
}
