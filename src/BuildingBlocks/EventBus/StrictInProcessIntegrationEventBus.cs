using SharedKernel;

namespace EventBus;

/// <summary>
/// Bus trong tiến trình báo lỗi: vẫn chạy hết mọi handler (một handler lỗi không chặn handler khác) nhưng nếu
/// có handler lỗi thì ném <see cref="AggregateException"/> gom tất cả lỗi sau khi chạy xong.
/// Dùng cho Outbox để biết sự kiện chưa được xử lý trọn vẹn và gửi lại; vì vậy handler phải idempotent
/// (handler đã thành công ở lần trước sẽ chạy lại ở lần gửi lại).
/// </summary>
public sealed class StrictInProcessIntegrationEventBus : IStrictIntegrationEventBus
{
    private readonly IServiceProvider _services;

    public StrictInProcessIntegrationEventBus(IServiceProvider services) => _services = services;

    public async Task PublishAsync<TEvent>(TEvent @event, CancellationToken cancellationToken = default)
        where TEvent : IIntegrationEvent
    {
        var failures = await HandlerInvoker.InvokeAllAsync(_services, @event, cancellationToken);
        if (failures.Count == 0) return;

        var handlers = string.Join(", ", failures.Select(f => f.Handler));
        throw new AggregateException(
            $"{failures.Count} handler lỗi khi xử lý sự kiện {typeof(TEvent).Name}: {handlers}.",
            failures.Select(f => f.Error));
    }
}
