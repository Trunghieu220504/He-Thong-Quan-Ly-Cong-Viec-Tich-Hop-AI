using EventBus;
using Infrastructure.Persistence.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaskManagement.Infrastructure.Persistence;

namespace TaskManagement.Infrastructure.Outbox;

/// <summary>
/// Bộ xử lý nền của outbox: định kỳ tìm các dòng chưa gửi được (tiến trình chết giữa lúc lưu và gửi, hoặc handler
/// lỗi) và gửi lại qua <see cref="IStrictIntegrationEventBus"/>.
/// <para>
/// Giao hàng là at-least-once: handler phải idempotent theo EventId. Mỗi dòng chạy trong một scope riêng để
/// lỗi (và trạng thái DbContext) của dòng này không lan sang dòng khác. Dòng lỗi quá <c>MaxAttempts</c> lần
/// được giữ nguyên cùng <c>LastError</c> để xử lý tay, không chặn các dòng còn lại.
/// </para>
/// </summary>
public sealed class OutboxProcessor(
    IServiceScopeFactory scopeFactory,
    OutboxEventRegistry registry,
    IOptions<OutboxProcessorOptions> options,
    ILogger<OutboxProcessor> logger,
    TimeProvider? clock = null) : BackgroundService
{
    private readonly OutboxProcessorOptions _options = options.Value;
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            logger.LogInformation("Bộ xử lý nền outbox đang tắt ({Section}:Enabled = false).", OutboxProcessorOptions.SectionName);
            return;
        }

        using var timer = new PeriodicTimer(_options.PollInterval, _clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await ProcessPendingAsync(stoppingToken);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    // Ví dụ DB chưa sẵn sàng: ghi log rồi thử lại ở lần quét sau, không làm chết bộ xử lý.
                    logger.LogWarning(ex, "Quét outbox thất bại; sẽ thử lại sau {Interval}.", _options.PollInterval);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Ứng dụng đang dừng.
        }
    }

    /// <summary>Quét một lượt và trả về số dòng đã gửi thành công.</summary>
    public async Task<int> ProcessPendingAsync(CancellationToken cancellationToken)
    {
        var ids = await FindDueMessageIdsAsync(cancellationToken);

        var delivered = 0;
        foreach (var id in ids)
        {
            try
            {
                if (await ProcessOneAsync(id, cancellationToken)) delivered++;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                // Ví dụ không lưu được kết quả: bỏ qua dòng này (lần quét sau thử lại), không chặn các dòng còn lại.
                logger.LogWarning(ex, "Xử lý dòng outbox {OutboxId} lỗi; sẽ thử lại ở lần quét sau.", id);
            }
        }

        if (ids.Count > 0)
            logger.LogInformation("Outbox: gửi lại thành công {Delivered}/{Total} sự kiện.", delivered, ids.Count);
        return delivered;
    }

    private async Task<List<Guid>> FindDueMessageIdsAsync(CancellationToken cancellationToken)
    {
        var dueBefore = _clock.GetUtcNow().UtcDateTime - _options.RetryDelay;

        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TaskManagementDbContext>();
        return await db.OutboxMessages
            .AsNoTracking()
            .Where(m => m.ProcessedAtUtc == null
                        && m.FailedAttempts < _options.MaxAttempts
                        && (m.LastAttemptAtUtc ?? m.OccurredAtUtc) <= dueBefore)
            .OrderBy(m => m.OccurredAtUtc)
            .Select(m => m.Id)
            .Take(_options.BatchSize)
            .ToListAsync(cancellationToken);
    }

    private async Task<bool> ProcessOneAsync(Guid id, CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TaskManagementDbContext>();
        var bus = scope.ServiceProvider.GetRequiredService<IStrictIntegrationEventBus>();

        // Nạp lại để chắc dòng vẫn chưa xử lý (request hoặc tiến trình khác có thể vừa gửi xong).
        var message = await db.OutboxMessages.SingleOrDefaultAsync(m => m.Id == id, cancellationToken);
        if (message is null || message.ProcessedAtUtc is not null) return false;

        try
        {
            await registry.PublishAsync(message, bus, cancellationToken);
            message.MarkProcessed(_clock.GetUtcNow().UtcDateTime);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            message.RecordFailure(_clock.GetUtcNow().UtcDateTime, ex);
            logger.LogWarning(ex, "Gửi lại sự kiện outbox {OutboxId} ({EventType}) thất bại lần {Attempt}/{Max}.",
                message.Id, message.EventType, message.FailedAttempts, _options.MaxAttempts);
            if (message.FailedAttempts >= _options.MaxAttempts)
                logger.LogError(
                    "Sự kiện outbox {OutboxId} ({EventType}) đã thất bại {Max} lần, dừng gửi lại; cần xử lý tay: {Error}",
                    message.Id, message.EventType, _options.MaxAttempts, message.LastError);
        }

        await db.SaveChangesAsync(cancellationToken);
        return message.ProcessedAtUtc is not null;
    }
}
