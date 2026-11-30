using SharedKernel;

namespace EventBus;

public interface IIntegrationEventBus
{
    Task PublishAsync<TEvent>(TEvent @event, CancellationToken cancellationToken = default)
        where TEvent : IIntegrationEvent;
}

public interface IIntegrationEventHandler<in TEvent> where TEvent : IIntegrationEvent
{
    Task Handle(TEvent @event, CancellationToken cancellationToken);
}

/// <summary>
/// Bus báo lỗi handler cho bên phát: <c>PublishAsync</c> ném <see cref="AggregateException"/> nếu có handler lỗi
/// (sau khi đã chạy hết các handler). Tách thành interface riêng để bus mặc định (bỏ qua lỗi) không bị đổi hành vi.
/// </summary>
public interface IStrictIntegrationEventBus : IIntegrationEventBus
{
}
