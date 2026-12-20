namespace TaskManagement.Domain.Entities;

public sealed class TaskAttachment
{
    public const int MaxFileNameLength = 180;

    private TaskAttachment() { }

    public TaskAttachment(Guid taskId, Guid projectId, Guid actorId, string fileName, string contentType, long size)
    {
        Id = Guid.NewGuid();
        TaskId = taskId;
        ProjectId = projectId;
        UploadedBy = actorId;
        FileName = fileName;
        ContentType = contentType;
        Size = size;
        CreatedAtUtc = DateTime.UtcNow;
    }

    public Guid Id { get; private set; }
    public Guid TaskId { get; private set; }
    public Guid ProjectId { get; private set; }
    public Guid UploadedBy { get; private set; }
    public string FileName { get; private set; } = string.Empty;
    public string ContentType { get; private set; } = string.Empty;
    public long Size { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public TaskAttachmentState State { get; private set; }
    public string ObjectKey => $"task-attachments/{ProjectId:N}/{TaskId:N}/{Id:N}";

    public void MarkReady() => State = TaskAttachmentState.Ready;
    public void MarkForDeletion() => State = TaskAttachmentState.DeletePending;
}

public enum TaskAttachmentState { UploadPending, Ready, DeletePending }
