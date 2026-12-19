using SharedKernel;

namespace TaskManagement.Domain.Entities;

public sealed class TaskComment
{
    private TaskComment() { }

    private TaskComment(Guid id, Guid taskId, Guid authorId, string body)
    {
        Id = id;
        TaskId = taskId;
        AuthorId = authorId;
        Body = body;
        CreatedAtUtc = DateTime.UtcNow;
        UpdatedAtUtc = CreatedAtUtc;
    }

    public Guid Id { get; private set; }
    public Guid TaskId { get; private set; }
    public Guid AuthorId { get; private set; }
    public string Body { get; private set; } = string.Empty;
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }
    public bool IsDeleted { get; private set; }

    public static Result<TaskComment> Create(Guid taskId, Guid authorId, string body)
    {
        if (taskId == Guid.Empty || authorId == Guid.Empty)
            return Result<TaskComment>.ValidationFailure("TaskId và AuthorId là bắt buộc.");
        if (string.IsNullOrWhiteSpace(body) || body.Trim().Length > 4000)
            return Result<TaskComment>.ValidationFailure("Nội dung bình luận phải từ 1 đến 4000 ký tự.");
        return Result<TaskComment>.Success(new TaskComment(Guid.NewGuid(), taskId, authorId, body.Trim()));
    }

    public Result Update(string body)
    {
        if (IsDeleted || string.IsNullOrWhiteSpace(body) || body.Trim().Length > 4000)
            return Result.ValidationFailure("Bình luận không hợp lệ.");
        Body = body.Trim();
        UpdatedAtUtc = DateTime.UtcNow;
        return Result.Success();
    }

    public void Delete()
    {
        IsDeleted = true;
        UpdatedAtUtc = DateTime.UtcNow;
    }
}
