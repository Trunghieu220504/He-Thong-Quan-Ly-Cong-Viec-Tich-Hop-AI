using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaskManagement.Contracts;

namespace TaskManagement.Infrastructure.Reminders;

public sealed class TaskDeadlineScanOptions
{
    public const string SectionName = "TaskDeadlineScan";

    public bool Enabled { get; set; } = true;
    public TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(5);
}

public sealed class TaskDeadlineScanner(
    IServiceScopeFactory scopeFactory,
    IOptions<TaskDeadlineScanOptions> options,
    ILogger<TaskDeadlineScanner> logger,
    TimeProvider? clock = null) : BackgroundService
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
            return;

        using var timer = new PeriodicTimer(options.Value.Interval, _clock);
        try
        {
            do
            {
                try
                {
                    await ScanAsync(stoppingToken);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning(ex, "Quét công việc sắp hết hạn thất bại, sẽ thử lại ở lần quét sau.");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The host is stopping.
        }
    }

    public async Task<int> ScanAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var tasks = scope.ServiceProvider.GetRequiredService<ITaskModuleApi>();
        return await tasks.QueueDueSoonRemindersAsync(_clock.GetUtcNow().UtcDateTime, cancellationToken);
    }
}
