using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RiskAI.Application.Scanning;

namespace RiskAI.Infrastructure.Scanning;

internal sealed class RiskScanWorker(IServiceScopeFactory scopes, TimeProvider clock,
    IOptions<RiskScanWorkerOptions> options, ILogger<RiskScanWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.Enabled) return;
        using var timer = new PeriodicTimer(settings.Interval, clock);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var scanner = scope.ServiceProvider.GetRequiredService<RiskScanner>();
                var result = await scanner.RunAsync(settings.Scan, stoppingToken);
                logger.LogInformation("Risk scan recorded {Recorded}, queued {Alerts} alerts and skipped {Unavailable} unavailable predictions.",
                    result.Recorded, result.AlertsQueued, result.Unavailable);

                var dispatcher = scope.ServiceProvider.GetRequiredService<RiskOutboxDispatcher>();
                await dispatcher.DispatchAsync(settings.Scan.PageSize, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(exception, "Risk scan failed. Retrying at the next interval.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}

internal sealed class RiskScanWorkerOptions
{
    public bool Enabled { get; set; }
    public TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(10);
    public RiskScanOptions Scan { get; set; } = new(100, 4, TimeSpan.FromSeconds(5), TimeSpan.FromHours(24));
}
