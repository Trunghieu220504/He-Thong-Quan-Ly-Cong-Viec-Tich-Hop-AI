namespace TaskManagement.Infrastructure.Outbox;

/// <summary>Cấu hình bộ xử lý nền của outbox (section <c>Outbox:Processor</c>).</summary>
public sealed class OutboxProcessorOptions
{
    public const string SectionName = "Outbox:Processor";

    /// <summary>Đặt false để không chạy bộ xử lý nền (ví dụ nhiều bản API chạy song song, chỉ một bản xử lý).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Khoảng cách giữa hai lần quét outbox.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Chỉ gửi lại dòng đã "cũ" hơn khoảng này (tính từ lần thử gần nhất, hoặc từ lúc phát sinh nếu chưa thử),
    /// để không giành việc với bước gửi tức thì của request vừa lưu xong.
    /// </summary>
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Quá số lần thất bại này thì bỏ cuộc và để dòng đó cho người xem <c>LastError</c>.</summary>
    public int MaxAttempts { get; set; } = 10;

    /// <summary>Số dòng tối đa xử lý trong một lần quét.</summary>
    public int BatchSize { get; set; } = 50;
}
