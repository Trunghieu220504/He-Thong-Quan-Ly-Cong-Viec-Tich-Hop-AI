using System.Text.Json;
using EventBus;
using Infrastructure.Persistence.Outbox;
using SharedKernel;

namespace TaskManagement.Infrastructure.Outbox;

/// <summary>
/// Danh bạ "tên kiểu sự kiện → cách dựng lại và gửi sự kiện". Outbox chỉ lưu <c>EventType</c> dạng chuỗi
/// (tên đầy đủ của kiểu) nên khi gửi lại cần biết chuỗi đó ứng với kiểu nào để giải mã payload.
/// Chỉ kiểu đã đăng ký mới gửi lại được; sự kiện mới của Task phải được thêm vào đây.
/// </summary>
public sealed class OutboxEventRegistry
{
    private readonly Dictionary<string, Func<IIntegrationEventBus, string, CancellationToken, Task>> _publishers = [];

    /// <summary>Tên kiểu (<c>EventType</c> trong outbox) của các sự kiện đã đăng ký.</summary>
    public IReadOnlyCollection<string> RegisteredTypes => _publishers.Keys;

    public OutboxEventRegistry Register<TEvent>() where TEvent : class, IIntegrationEvent
    {
        _publishers[typeof(TEvent).FullName ?? typeof(TEvent).Name] = (bus, payload, cancellationToken) =>
        {
            var @event = JsonSerializer.Deserialize<TEvent>(payload, OutboxMessage.JsonOptions)
                ?? throw new InvalidOperationException($"Payload của {typeof(TEvent).Name} rỗng.");
            return bus.PublishAsync(@event, cancellationToken);
        };
        return this;
    }

    /// <summary>Giải mã payload và gửi tới bus. Ném lỗi nếu kiểu chưa đăng ký hoặc payload không đọc được.</summary>
    public Task PublishAsync(OutboxMessage message, IIntegrationEventBus bus, CancellationToken cancellationToken)
    {
        if (!_publishers.TryGetValue(message.EventType, out var publish))
            throw new InvalidOperationException(
                $"Kiểu sự kiện '{message.EventType}' chưa được đăng ký trong OutboxEventRegistry.");

        return publish(bus, message.Payload, cancellationToken);
    }
}
