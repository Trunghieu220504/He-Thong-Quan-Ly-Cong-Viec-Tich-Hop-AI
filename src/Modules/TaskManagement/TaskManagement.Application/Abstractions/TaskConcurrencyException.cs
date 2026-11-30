namespace TaskManagement.Application.Abstractions;

/// <summary>
/// Công việc đã bị người khác sửa giữa lúc đọc và lúc lưu (vi phạm concurrency token).
/// Do tầng lưu trữ ném để Application không phải biết EF Core; handler chuyển thành lỗi Conflict (409).
/// </summary>
public sealed class TaskConcurrencyException(Exception? inner = null)
    : Exception("Công việc đã được người khác thay đổi. Hãy tải lại rồi sửa lại.", inner);
