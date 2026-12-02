using System.Text.Json;
using System.Text.Json.Serialization;
using SharedKernel;

namespace Infrastructure.Persistence.Outbox;

/// <summary>
/// Một dòng của bảng <c>outbox_messages</c>: sự kiện tích hợp được ghi CÙNG transaction với thay đổi nghiệp vụ,
/// nên "đã lưu task" và "đã ghi nhận sự kiện" thành công hoặc thất bại cùng nhau.
/// <para>
/// <see cref="ProcessedAtUtc"/> = null nghĩa là chưa chắc đã gửi tới subscriber. Giao hàng là at-least-once:
/// bên nhận phải idempotent theo EventId (Notifications đã dùng unique index EventId + UserId).
/// </para>
/// <para>
/// Mỗi lần gửi thất bại được ghi bằng <see cref="RecordFailure"/> để bộ xử lý nền gửi lại sau một khoảng chờ
/// và dừng khi quá số lần cho phép (dòng đó cần người xem <see cref="LastError"/>).
/// </para>
/// </summary>
public sealed class OutboxMessage
{
    public const int EventTypeMaxLength = 300;
    public const int LastErrorMaxLength = 2000;

    /// <summary>Cấu hình JSON dùng chung để ghi và đọc lại payload (enum dạng chuỗi cho dễ đọc khi gỡ lỗi).</summary>
    public static JsonSerializerOptions JsonOptions { get; } = CreateJsonOptions();

    private OutboxMessage() { }

    public Guid Id { get; private set; }

    /// <summary>Tên đầy đủ (namespace + tên) của kiểu sự kiện, dùng để dựng lại kiểu khi gửi lại.</summary>
    public string EventType { get; private set; } = string.Empty;

    public string Payload { get; private set; } = string.Empty;

    public DateTime OccurredAtUtc { get; private set; }

    public DateTime? ProcessedAtUtc { get; private set; }

    /// <summary>Số lần gửi thất bại cho tới nay (gửi thành công không tăng).</summary>
    public int FailedAttempts { get; private set; }

    /// <summary>Thời điểm gửi thất bại gần nhất; bộ xử lý nền dùng để tính khoảng chờ trước khi gửi lại.</summary>
    public DateTime? LastAttemptAtUtc { get; private set; }

    /// <summary>Lý do thất bại gần nhất (đã cắt ngắn); xóa khi gửi thành công.</summary>
    public string? LastError { get; private set; }

    public static OutboxMessage Create<TEvent>(TEvent @event, DateTime occurredAtUtc) where TEvent : IIntegrationEvent
    {
        ArgumentNullException.ThrowIfNull(@event);
        var type = @event.GetType();
        return new OutboxMessage
        {
            Id = Guid.NewGuid(),
            EventType = type.FullName ?? type.Name,
            // Serialize theo kiểu thật của đối tượng, không theo TEvent (TEvent có thể là interface).
            Payload = JsonSerializer.Serialize(@event, type, JsonOptions),
            OccurredAtUtc = DateTime.SpecifyKind(occurredAtUtc, DateTimeKind.Utc)
        };
    }

    public void MarkProcessed(DateTime processedAtUtc)
    {
        ProcessedAtUtc = DateTime.SpecifyKind(processedAtUtc, DateTimeKind.Utc);
        LastError = null;
    }

    /// <summary>Ghi nhận một lần gửi thất bại; dòng vẫn chưa xử lý để được gửi lại.</summary>
    public void RecordFailure(DateTime attemptedAtUtc, Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        FailedAttempts++;
        LastAttemptAtUtc = DateTime.SpecifyKind(attemptedAtUtc, DateTimeKind.Utc);
        var text = Describe(error);
        LastError = text.Length <= LastErrorMaxLength ? text : text[..LastErrorMaxLength];
    }

    /// <summary>Mô tả lỗi để người vận hành đọc được nguyên nhân; lỗi gộp (bus báo lỗi handler) thì liệt kê từng lỗi con.</summary>
    private static string Describe(Exception error) => error is AggregateException aggregate
        ? $"{aggregate.Message} | {string.Join(" | ", aggregate.Flatten().InnerExceptions.Select(Describe))}"
        : $"{error.GetType().Name}: {error.Message}";

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}
