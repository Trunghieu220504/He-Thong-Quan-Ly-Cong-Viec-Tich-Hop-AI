using SharedKernel;
using Projects.Domain.Enums;

namespace Projects.Domain.Entities;

public sealed class Project : AggregateRoot<Guid>
{
    private readonly List<ProjectMember> _members = new();
    private readonly List<ProjectMilestone> _milestones = new();

    public string Name { get; private set; } = string.Empty;
    public string? Description { get; private set; }
    public Guid OwnerId { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? UpdatedAt { get; private set; }
    public DateTime? StartDate { get; private set; }
    public DateTime? EndDate { get; private set; }
    public DateTime? ArchivedAt { get; private set; }
    public int Version { get; private set; } = 1;

    public IReadOnlyCollection<ProjectMember> Members => _members.AsReadOnly();
    public IReadOnlyCollection<ProjectMilestone> Milestones => _milestones.AsReadOnly();

    private Project() { }

    public static Result<Project> Create(string name, string? description, Guid ownerId)
        => Create(name, description, ownerId, null, null);

    public static Result<Project> Create(string name, string? description, Guid ownerId, DateTime? startDate, DateTime? endDate)
    {
        if (ownerId == Guid.Empty)
        {
            return Result<Project>.Failure("OwnerId không hợp lệ.");
        }

        var project = new Project
        {
            Id = Guid.NewGuid(),
            OwnerId = ownerId,
            CreatedAt = DateTime.UtcNow
        };
        var details = project.SetDetails(name, description, startDate, endDate);
        if (details.IsFailure)
            return Result<Project>.ValidationFailure(details.Error!);

        // Khi tạo dự án, tự động thêm Owner vào danh sách Member
        project._members.Add(ProjectMember.Create(project.Id, ownerId, ProjectRole.Owner));

        return Result<Project>.Success(project);
    }

    public Result Update(string name, string? description, DateTime? startDate, DateTime? endDate)
    {
        if (ArchivedAt.HasValue) return Result.Conflict("Dự án đã lưu trữ.");
        var details = SetDetails(name, description, startDate, endDate);
        if (details.IsSuccess) MarkChanged();
        return details;
    }

    private Result SetDetails(string name, string? description, DateTime? startDate, DateTime? endDate)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 200)
            return Result.ValidationFailure("Tên dự án phải có từ 1 đến 200 ký tự.");
        if (description?.Trim().Length > 2000)
            return Result.ValidationFailure("Mô tả không được vượt quá 2000 ký tự.");

        startDate = AsUtc(startDate);
        endDate = AsUtc(endDate);
        if (startDate > endDate)
            return Result.ValidationFailure("Ngày kết thúc không được trước ngày bắt đầu.");

        Name = name.Trim();
        Description = description?.Trim();
        StartDate = startDate;
        EndDate = endDate;
        return Result.Success();
    }

    public void Archive()
    {
        if (ArchivedAt.HasValue) return;
        MarkChanged();
        ArchivedAt = UpdatedAt;
    }

    public Result AddMember(Guid userId, ProjectRole role)
    {
        if (ArchivedAt.HasValue) return Result.Conflict("Dự án đã lưu trữ.");
        if (role == ProjectRole.Owner || !Enum.IsDefined(role))
            return Result.ValidationFailure("Vai trò thành viên không hợp lệ.");

        if (userId == Guid.Empty)
        {
            return Result.Failure("UserId không hợp lệ.");
        }

        if (_members.Any(m => m.UserId == userId))
        {
            return Result.Conflict("Người dùng đã là thành viên của dự án này.");
        }

        _members.Add(ProjectMember.Create(Id, userId, role));
        MarkChanged();

        return Result.Success();
    }

    public void ChangeMemberRole(ProjectMember member, ProjectRole role)
    {
        if (member.Role == role) return;
        member.UpdateRole(role);
        MarkChanged();
    }

    public void RemoveMember(ProjectMember member)
    {
        _members.Remove(member);
        MarkChanged();
    }

    public ProjectMilestone AddMilestone(string name, DateTime dueDate, MilestoneStatus status, Guid[] taskIds)
    {
        var milestone = ProjectMilestone.Create(Id, name, dueDate, status, taskIds);
        _milestones.Add(milestone);
        MarkChanged();
        return milestone;
    }

    public void UpdateMilestone(ProjectMilestone milestone, string name, DateTime dueDate, MilestoneStatus status, Guid[] taskIds)
    {
        milestone.Update(name, dueDate, status, taskIds);
        MarkChanged();
    }

    public void RemoveMilestone(ProjectMilestone milestone)
    {
        _milestones.Remove(milestone);
        MarkChanged();
    }

    private void MarkChanged()
    {
        Version++;
        UpdatedAt = DateTime.UtcNow;
    }

    internal static DateTime? AsUtc(DateTime? value) => value is null ? null
        : value.Value.Kind == DateTimeKind.Local ? value.Value.ToUniversalTime()
        : DateTime.SpecifyKind(value.Value, DateTimeKind.Utc);
}
