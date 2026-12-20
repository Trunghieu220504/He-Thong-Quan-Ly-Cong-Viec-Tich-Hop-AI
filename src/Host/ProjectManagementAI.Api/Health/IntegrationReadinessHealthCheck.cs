using System.Net.Sockets;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace ProjectManagementAI.Api.Health;

public sealed class IntegrationReadinessHealthCheck(IConfiguration configuration, IHttpClientFactory clients) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        var dependency = "storage";
        try
        {
            var http = clients.CreateClient(nameof(IntegrationReadinessHealthCheck));
            using var storage = await http.GetAsync(new Uri(new Uri(configuration["Storage:Endpoint"]!), "/minio/health/ready"), timeout.Token);
            if (!storage.IsSuccessStatusCode) return HealthCheckResult.Unhealthy("Private storage is not ready.");
            dependency = "SMTP";
            using var smtp = new TcpClient();
            await smtp.ConnectAsync(configuration["Smtp:Host"]!, configuration.GetValue<int>("Smtp:Port"), timeout.Token);
            using var reader = new StreamReader(smtp.GetStream());
            var greeting = await reader.ReadLineAsync(timeout.Token);
            if (greeting is null || !greeting.StartsWith("220 ", StringComparison.Ordinal))
                return HealthCheckResult.Unhealthy("Test SMTP did not return a ready greeting.");
            return HealthCheckResult.Healthy("Private storage and test SMTP are ready.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            // Avoid exposing dependency URLs or credentials through health output.
            return HealthCheckResult.Unhealthy($"Integration {dependency} is unavailable or timed out.");
        }
    }
}
