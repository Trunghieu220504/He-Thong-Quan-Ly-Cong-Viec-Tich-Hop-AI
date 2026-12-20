using RiskAI.Application.Scanning;
using RiskAI.Contracts;
using RiskAI.Domain;

namespace RiskAI.Infrastructure.Scanning;

internal sealed class ApprovedRiskPredictor(IRiskAiClient client) : IApprovedRiskPredictor
{
    public async Task<(RiskLevel Level, string ModelVersion)> PredictAsync(
        RiskAiRequest request, CancellationToken cancellationToken)
    {
        var result = await client.PredictAsync(request, cancellationToken);
        if (!result.ApprovedForAlerts || string.IsNullOrWhiteSpace(result.ModelVersion))
            throw new RiskAiUnavailableException("Mô hình chưa được duyệt để gửi cảnh báo.");

        return (result.Risk switch
        {
            "low" => RiskLevel.Low,
            "medium" => RiskLevel.Medium,
            "high" => RiskLevel.High,
            _ => throw new RiskAiUnavailableException("AI service trả mức rủi ro không hợp lệ.")
        }, result.ModelVersion);
    }
}
