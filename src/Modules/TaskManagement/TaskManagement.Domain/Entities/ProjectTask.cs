using SharedKernel;
using TaskManagement.Domain.Enums;

namespace TaskManagement.Domain.Entities;

public sealed record TaskChecklistItem(string Title, bool Done);

public sealed class ProjectTask : AggregateRoot<Guid>
{
    public const int TitleMaxLength = 200;
    public const int DescriptionMaxLength = 2000;
    public const int InitialVersion = 1;

    public Guid ProjectId { get; private set; }
    public Guid? ParentTaskId { get; private set; }
    public string Title { get; private set; } = string.Empty;
    public string? Description { get; private set; }
    public ProjectTaskStatus Status { get; private set; }
    public TaskPriority Priority { get; private set; }
    public Guid? AssigneeId { get; private set; }
    public DateTime? DueDate { get; private set; }
    public double? EstimatedHours { get; private set; }
    public int ProgressPercent { get; private set; }
    public string ChecklistJson { get; private set; } = "[]";
    public IReadOnlyList<TaskChecklistItem> Subtasks => System.Text.Json.JsonSerializer.Deserialize<TaskChecklistItem[]>(ChecklistJson)!;
    public string LabelsCsv { get; private set; } = string.Empty;
    public Guid CreatedBy { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? UpdatedAt { get; private set; }

    /// <summary>Xóa mềm: dòng vẫn còn trong DB để giữ lịch sử, nhưng mọi truy vấn mặc định đều bỏ qua.</summary>
    public bool IsDeleted { get; private set; }
    public DateTime? DeletedAt { get; private set; }
    public Guid? DeletedBy { get; private set; }

    /// <summary>
    /// Phiên bản của công việc, tăng 1 sau mỗi thay đổi thật sự. Client gửi lại phiên bản đã đọc khi sửa;
    /// khác phiên bản hiện tại nghĩa là người khác đã sửa trước (xem <see cref="EnsureVersion"/>). Đồng thời là
    /// concurrency token của EF để chặn hai lần lưu đồng thời cùng đọc một phiên bản.
    /// </summary>
    public int Version { get; private set; } = InitialVersion;

    private ProjectTask() { }

    public static Result<ProjectTask> Create(
        Guid projectId,
        string title,
        string? description,
        TaskPriority priority,
        Guid? assigneeId,
        DateTime? dueDate,
        Guid createdBy, double? estimatedHours = null, int progressPercent = 0,
        IReadOnlyCollection<string>? labels = null, IReadOnlyList<TaskChecklistItem>? subtasks = null)
    {
        if (projectId == Guid.Empty)
            return Result<ProjectTask>.Failure("ProjectId không hợp lệ.");

        if (createdBy == Guid.Empty)
            return Result<ProjectTask>.Failure("CreatedBy không hợp lệ.");

        if (string.IsNullOrWhiteSpace(title))
            return Result<ProjectTask>.Failure("Tiêu đề công việc không được để trống.");

        if (title.Trim().Length > TitleMaxLength)
            return Result<ProjectTask>.Failure($"Tiêu đề công việc không được vượt quá {TitleMaxLength} ký tự.");

        if (description is not null && description.Trim().Length > DescriptionMaxLength)
            return Result<ProjectTask>.Failure($"Mô tả công việc không được vượt quá {DescriptionMaxLength} ký tự.");

        if (!Enum.IsDefined(priority))
            return Result<ProjectTask>.Failure("Mức ưu tiên không hợp lệ.");

        if (assigneeId == Guid.Empty)
            return Result<ProjectTask>.Failure("AssigneeId không hợp lệ.");

        var task = new ProjectTask
        {
            Id = Guid.NewGuid(),
            ProjectId = projectId,
            Title = title.Trim(),
            Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
            Status = ProjectTaskStatus.Todo,
            Priority = priority,
            AssigneeId = assigneeId,
            DueDate = NormalizeToUtc(dueDate),
            CreatedBy = createdBy,
            CreatedAt = DateTime.UtcNow
        };

        var updated = task.Update(title, description, priority, dueDate, estimatedHours, progressPercent, labels, subtasks);
        if (updated.IsFailure) return Result<ProjectTask>.ValidationFailure(updated.Error!);
        task.UpdatedAt = null;
        task.Version = InitialVersion; // Update ở trên chỉ để dùng lại bước kiểm tra, tạo mới vẫn là phiên bản đầu.
        return Result<ProjectTask>.Success(task);
    }

    /// <summary>
    /// Kiểm tra phiên bản client đã đọc còn khớp hiện tại không. <c>null</c> = client không gửi phiên bản,
    /// bỏ qua kiểm tra này (vẫn còn chặn của concurrency token lúc lưu).
    /// </summary>
    public Result EnsureVersion(int? expectedVersion) =>
        expectedVersion is { } expected && expected != Version
            ? Result.Conflict("Công việc đã được người khác thay đổi. Hãy tải lại rồi sửa lại.")
            : Result.Success();

    public Result Update(string title, string? description, TaskPriority priority, DateTime? dueDate,
        double? estimatedHours, int progressPercent, IReadOnlyCollection<string>? labels = null, IReadOnlyList<TaskChecklistItem>? subtasks = null)
    {
        if (string.IsNullOrWhiteSpace(title) || title.Trim().Length > TitleMaxLength)
            return Result.ValidationFailure("Tiêu đề không hợp lệ.");
        if (description?.Trim().Length > DescriptionMaxLength || !Enum.IsDefined(priority))
            return Result.ValidationFailure("Mô tả hoặc mức ưu tiên không hợp lệ.");
        if (estimatedHours is { } hours && (!double.IsFinite(hours) || hours < 0 || hours > 1000))
            return Result.ValidationFailure("Giờ ước tính phải từ 0 đến 1000.");
        if (progressPercent is < 0 or > 100)
            return Result.ValidationFailure("Tiến độ phải từ 0 đến 100.");
        var normalizedLabels = labels is null ? null : NormalizeLabels(labels);
        if (normalizedLabels?.Length > 2000 || labels?.Any(label => label?.Trim().Length > 100 || label?.Contains(',') == true) == true)
            return Result.ValidationFailure("Mỗi nhãn tối đa 100 ký tự, không chứa dấu phẩy. Tổng độ dài tối đa 2000 ký tự.");
        if (subtasks is not null)
        {
            if (subtasks.Count > 100 || subtasks.Any(item => item is null || string.IsNullOrWhiteSpace(item.Title) || item.Title.Trim().Length > TitleMaxLength))
                return Result.ValidationFailure("Tối đa 100 công việc con, mỗi tiêu đề từ 1 đến 200 ký tự.");
            ChecklistJson = System.Text.Json.JsonSerializer.Serialize(subtasks.Select(item => item with { Title = item.Title.Trim() }));
        }
        Title = title.Trim();
        Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        Priority = priority;
        DueDate = NormalizeToUtc(dueDate);
        EstimatedHours = estimatedHours;
        ProgressPercent = Status == ProjectTaskStatus.Done ? 100 : progressPercent;
        if (normalizedLabels is not null) LabelsCsv = normalizedLabels;
        MarkModified();
        return Result.Success();
    }

    public IReadOnlyList<string> Labels => LabelsCsv
        .Trim(',')
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public Result ReplaceLabels(IEnumerable<string> labels)
    {
        var normalized = NormalizeLabels(labels);
        if (normalized.Length > 2000)
            return Result.ValidationFailure("Tổng độ dài nhãn không được vượt quá 2000 ký tự.");

        if (LabelsCsv != normalized)
        {
            LabelsCsv = normalized;
            MarkModified();
        }

        return Result.Success();
    }

    private static string NormalizeLabels(IEnumerable<string>? labels)
    {
        if (labels is null) return string.Empty;
        var values = labels
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim().ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToArray();
        return values.Length == 0 ? string.Empty : $",{string.Join(',', values)},";
    }

    public Result ChangeStatus(ProjectTaskStatus status)
    {
        if (!Enum.IsDefined(status))
            return Result.Failure("Trạng thái công việc không hợp lệ.");

        if (Status == status)
            return Result.Success();

        Status = status;
        if (status == ProjectTaskStatus.Done) ProgressPercent = 100;
        MarkModified();
        return Result.Success();
    }

    public void SetParent(Guid? parentTaskId)
    {
        if (ParentTaskId == parentTaskId)
            return;

        ParentTaskId = parentTaskId;
        MarkModified();
    }

    public void RecordHierarchyChange() => MarkModified();

    /// <summary>Gán công việc cho một thành viên; <c>null</c> để bỏ gán.</summary>
    public Result Assign(Guid? assigneeId)
    {
        if (assigneeId == Guid.Empty)
            return Result.Failure("AssigneeId không hợp lệ.");

        if (AssigneeId == assigneeId)
            return Result.Success();

        AssigneeId = assigneeId;
        MarkModified();
        return Result.Success();
    }

    /// <summary>
    /// Xóa mềm công việc (tính là một thay đổi nên tăng <see cref="Version"/>). Gọi lại trên task đã xóa không đổi gì
    /// (giữ người và thời điểm xóa đầu tiên).
    /// </summary>
    public Result Delete(Guid deletedBy)
    {
        if (deletedBy == Guid.Empty)
            return Result.Failure("DeletedBy không hợp lệ.");

        if (IsDeleted)
            return Result.Success();

        IsDeleted = true;
        DeletedBy = deletedBy;
        MarkModified();
        DeletedAt = UpdatedAt;
        return Result.Success();
    }

    private void MarkModified()
    {
        UpdatedAt = DateTime.UtcNow;
        Version++;
    }

    // Npgsql chỉ ghi timestamptz với DateTime Kind=Utc; ngày không kèm múi giờ được coi là UTC.
    private static DateTime? NormalizeToUtc(DateTime? value)
    {
        if (value is not { } date) return null;

        return date.Kind switch
        {
            DateTimeKind.Utc => date,
            DateTimeKind.Local => date.ToUniversalTime(),
            _ => DateTime.SpecifyKind(date, DateTimeKind.Utc)
        };
    }
}
