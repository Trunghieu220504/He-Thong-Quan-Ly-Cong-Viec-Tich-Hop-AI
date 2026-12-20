namespace TaskManagement.Application.Abstractions;

public interface ITaskAttachmentStorage
{
    bool IsConfigured { get; }
    Task UploadAsync(string key, Stream content, CancellationToken ct);
    Task DeleteAsync(string key, CancellationToken ct);
    Task<string> GetDownloadUrlAsync(string key, string fileName, DateTime expiresAtUtc);
}

public sealed class TaskAttachmentStorageException(Exception innerException)
    : Exception("Task attachment storage is unavailable.", innerException);
