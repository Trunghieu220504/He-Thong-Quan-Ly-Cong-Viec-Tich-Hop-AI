using EventBus;
using Infrastructure.Persistence.Outbox;
using Microsoft.Extensions.Logging;
using SharedKernel;
using TaskManagement.Application.Abstractions;

namespace TaskManagement.Infrastructure.Persistence;

/// <summary>
/// Outbox dùng chính <see cref="TaskManagementDbContext"/> của request: dòng outbox nằm trong cùng
/// <c>SaveChanges</c> (cùng transaction) với thay đổi của task.
/// <para>
/// <see cref="DispatchAsync"/> gửi tức thì qua <see cref="IStrictIntegrationEventBus"/> (bus báo lỗi handler) rồi
/// đánh dấu đã xử lý. Gửi lỗi thì ghi nhận lần thất bại vào dòng outbox để <see cref="Outbox.OutboxProcessor"/>
/// gửi lại sau. Lỗi gửi/đánh dấu sau khi task đã lưu chỉ được ghi log, không làm hỏng request.
/// </para>
/// </summary>
internal sealed class EfIntegrationEventOutbox(
    TaskManagementDbContext db,
    IStrictIntegrationEventBus eventBus,
    ILogger<EfIntegrationEventOutbox> logger,
    TimeProvider? clock = null) : IIntegrationEventOutbox
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly List<(OutboxMessage Message, Func<CancellationToken, Task> Publish)> _pending = [];

    public void Enqueue<TEvent>(TEvent @event) where TEvent : IIntegrationEvent
    {
        var message = OutboxMessage.Create(@event, _clock.GetUtcNow().UtcDateTime);
        db.OutboxMessages.Add(message);
        _pending.Add((message, ct => eventBus.PublishAsync(@event, ct)));
    }

    public async Task DispatchAsync(CancellationToken cancellationToken = default)
    {
        if (_pending.Count == 0) return;
        var batch = _pending.ToArray();
        _pending.Clear();

        foreach (var (message, publish) in batch)
        {
            try
            {
                await publish(cancellationToken);
                message.MarkProcessed(_clock.GetUtcNow().UtcDateTime);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw; // request bị hủy: giữ dòng chưa xử lý để gửi lại sau
            }
            catch (Exception ex)
            {
                message.RecordFailure(_clock.GetUtcNow().UtcDateTime, ex);
                logger.LogWarning(ex, "Gửi tức thì sự kiện outbox {OutboxId} ({EventType}) thất bại; để bộ xử lý nền gửi lại.",
                    message.Id, message.EventType);
            }
        }

        try
        {
            // Lưu kết quả (đã xử lý hoặc ghi nhận thất bại) của cả lô trong một lần.
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Task đã lưu; chưa đánh dấu được thì sự kiện có thể bị gửi lại (an toàn vì subscriber idempotent).
            logger.LogWarning(ex, "Không lưu được kết quả gửi của {Count} dòng outbox; có thể sẽ bị gửi lại.", batch.Length);
        }
    }
}
