namespace TaskManagement.Domain.Entities;

public sealed class TaskAuditEntry
{
    private TaskAuditEntry() { }

    private TaskAuditEntry(Guid id, Guid taskId, Guid actorId, string action, string? beforeValue, string? afterValue)
    {
        Id = id;
        TaskId = taskId;
        ActorId = actorId;
        Action = action;
        BeforeValue = beforeValue;
        AfterValue = afterValue;
        CreatedAtUtc = DateTime.UtcNow;
    }

    public Guid Id { get; private set; }
    public Guid TaskId { get; private set; }
    public Guid ActorId { get; private set; }
    public string Action { get; private set; } = string.Empty;
    public string? BeforeValue { get; private set; }
    public string? AfterValue { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }

    public static TaskAuditEntry Create(Guid taskId, Guid actorId, string action, string? beforeValue, string? afterValue) =>
        new(Guid.NewGuid(), taskId, actorId, action, beforeValue, afterValue);
}
