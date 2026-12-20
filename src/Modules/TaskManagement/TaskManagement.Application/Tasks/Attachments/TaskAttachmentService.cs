using System.Globalization;
using Projects.Contracts;
using SharedKernel;
using TaskManagement.Application.Abstractions;
using TaskManagement.Domain.Entities;

namespace TaskManagement.Application.Tasks.Attachments;

public sealed record TaskAttachmentDto(Guid Id, string FileName, string ContentType, long Size, Guid UploadedBy, DateTime CreatedAtUtc);
public sealed record TaskAttachmentDownload(string Url, DateTime ExpiresAtUtc);

public sealed class TaskAttachmentService(
    ITaskRepository tasks, ITaskAttachmentRepository attachments, ITaskAttachmentStorage storage,
    IProjectsModuleApi projects, ITaskManagementUnitOfWork unitOfWork)
{
    public const int MaxFileBytes = 10 * 1024 * 1024;
    public const int MaxRequestBytes = MaxFileBytes + 64 * 1024;

    public async Task<Result<TaskAttachmentDto>> UploadAsync(
        Guid taskId, Guid actorId, string fileName, long size, Stream content, CancellationToken ct)
    {
        var access = await GetAccessibleTaskAsync(taskId, actorId, write: true, ct);
        if (access.IsFailure)
            return ProjectAccess.ToFailure<TaskAttachmentDto>(access);
        if (!storage.IsConfigured)
            return Result<TaskAttachmentDto>.Failure("Kho tệp đính kèm chưa được cấu hình.");
        if (size is <= 0 or > MaxFileBytes)
            return Result<TaskAttachmentDto>.ValidationFailure("Tệp phải có dung lượng từ 1 byte đến 10 MiB.");

        fileName = fileName.Trim();
        if (fileName.Length is 0 or > TaskAttachment.MaxFileNameLength ||
            fileName.IndexOfAny(['/', '\\', ':']) >= 0 ||
            fileName.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format))
            return Result<TaskAttachmentDto>.ValidationFailure("Tên tệp không hợp lệ.");
        var contentType = await GetContentTypeAsync(fileName, content, ct);
        if (contentType is null)
            return Result<TaskAttachmentDto>.ValidationFailure("Chỉ chấp nhận tệp PDF, PNG hoặc JPEG có định dạng phù hợp.");

        var attachment = new TaskAttachment(taskId, access.Value!.ProjectId, actorId, fileName, contentType, size);
        attachments.Add(attachment);
        var staged = await TaskConcurrency.SaveAsync(unitOfWork, ct);
        if (staged.IsFailure)
            return ProjectAccess.ToFailure<TaskAttachmentDto>(staged);

        try
        {
            await storage.UploadAsync(attachment.ObjectKey, content, ct);
        }
        catch (TaskAttachmentStorageException)
        {
            attachment.MarkForDeletion();
            await TaskConcurrency.SaveAsync(unitOfWork, ct);
            return Result<TaskAttachmentDto>.Failure("Kho tệp đính kèm tạm thời không khả dụng.");
        }

        // Recheck membership and task availability after the external upload.
        var currentAccess = await GetAccessibleTaskAsync(taskId, actorId, write: true, ct);
        if (currentAccess.IsFailure)
        {
            attachment.MarkForDeletion();
            await TaskConcurrency.SaveAsync(unitOfWork, ct);
            return ProjectAccess.ToFailure<TaskAttachmentDto>(currentAccess);
        }

        attachment.MarkReady();
        unitOfWork.AddAuditEntry(TaskAuditEntry.Create(taskId, actorId, "task.attachment.added", null, attachment.Id.ToString()));
        var saved = await TaskConcurrency.SaveAsync(unitOfWork, ct);
        return saved.IsSuccess ? Result<TaskAttachmentDto>.Success(ToDto(attachment))
            : ProjectAccess.ToFailure<TaskAttachmentDto>(saved);
    }

    public async Task<Result<IReadOnlyList<TaskAttachmentDto>>> ListAsync(
        Guid taskId, Guid actorId, int page, int pageSize, CancellationToken ct)
    {
        var access = await GetAccessibleTaskAsync(taskId, actorId, write: false, ct);
        if (access.IsFailure)
            return ProjectAccess.ToFailure<IReadOnlyList<TaskAttachmentDto>>(access);
        if (page is < 1 or > 100_000 || pageSize is < 1 or > 100)
            return Result<IReadOnlyList<TaskAttachmentDto>>.ValidationFailure("Trang hoặc kích thước trang không hợp lệ.");
        var items = await attachments.ListReadyAsync(taskId, page, pageSize, ct);
        return Result<IReadOnlyList<TaskAttachmentDto>>.Success(items.Select(ToDto).ToArray());
    }

    public async Task<Result<TaskAttachmentDownload>> DownloadAsync(Guid taskId, Guid id, Guid actorId, CancellationToken ct)
    {
        var access = await GetAccessibleTaskAsync(taskId, actorId, write: false, ct);
        if (access.IsFailure)
            return ProjectAccess.ToFailure<TaskAttachmentDownload>(access);
        var attachment = await attachments.FindReadyAsync(taskId, id, ct);
        if (attachment is null)
            return Result<TaskAttachmentDownload>.NotFound("Không tìm thấy tệp đính kèm.");
        if (!storage.IsConfigured)
            return Result<TaskAttachmentDownload>.Failure("Kho tệp đính kèm chưa được cấu hình.");

        var expiresAtUtc = DateTime.UtcNow.AddMinutes(2);
        try
        {
            var url = await storage.GetDownloadUrlAsync(attachment.ObjectKey, attachment.FileName, expiresAtUtc);
            return Result<TaskAttachmentDownload>.Success(new(url, expiresAtUtc));
        }
        catch (TaskAttachmentStorageException)
        {
            return Result<TaskAttachmentDownload>.Failure("Kho tệp đính kèm tạm thời không khả dụng.");
        }
    }

    public async Task<Result> DeleteAsync(Guid taskId, Guid id, Guid actorId, CancellationToken ct)
    {
        var access = await GetAccessibleTaskAsync(taskId, actorId, write: true, ct);
        if (access.IsFailure)
            return access;
        var attachment = await attachments.FindReadyAsync(taskId, id, ct);
        if (attachment is null)
            return Result.NotFound("Không tìm thấy tệp đính kèm.");
        if (attachment.UploadedBy != actorId)
        {
            var manager = await ProjectAccess.RequireManagerAsync(projects, attachment.ProjectId, actorId,
                "Chỉ người tải lên, Owner hoặc Admin được xóa tệp đính kèm.", ct);
            if (manager.IsFailure)
                return manager;
        }

        attachment.MarkForDeletion();
        unitOfWork.AddAuditEntry(TaskAuditEntry.Create(taskId, actorId, "task.attachment.deleted", attachment.Id.ToString(), null));
        return await TaskConcurrency.SaveAsync(unitOfWork, ct);
    }

    private async Task<Result<ProjectTask>> GetAccessibleTaskAsync(Guid taskId, Guid actorId, bool write, CancellationToken ct)
    {
        var task = await tasks.GetByIdAsync(taskId, ct);
        if (task is null)
            return Result<ProjectTask>.NotFound("Không tìm thấy công việc.");
        var access = await ProjectAccess.RequireAsync(projects, task.ProjectId, actorId, write, ct);
        return access.IsSuccess ? Result<ProjectTask>.Success(task) : ProjectAccess.ToFailure<ProjectTask>(access);
    }

    private static async Task<string?> GetContentTypeAsync(string fileName, Stream content, CancellationToken ct)
    {
        var header = new byte[8];
        var read = await content.ReadAtLeastAsync(header, header.Length, false, ct);
        content.Position = 0;
        return Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".pdf" when read >= 5 && header.AsSpan(0, 5).SequenceEqual("%PDF-"u8) => "application/pdf",
            ".png" when read == 8 && header.AsSpan().SequenceEqual<byte>([137, 80, 78, 71, 13, 10, 26, 10]) => "image/png",
            ".jpg" or ".jpeg" when read >= 3 && header.AsSpan(0, 3).SequenceEqual<byte>([255, 216, 255]) => "image/jpeg",
            _ => null
        };
    }

    private static TaskAttachmentDto ToDto(TaskAttachment row) =>
        new(row.Id, row.FileName, row.ContentType, row.Size, row.UploadedBy, row.CreatedAtUtc);
}
