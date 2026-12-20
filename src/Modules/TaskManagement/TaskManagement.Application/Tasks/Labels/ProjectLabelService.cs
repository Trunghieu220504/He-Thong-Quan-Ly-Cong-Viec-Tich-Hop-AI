using Identity.Contracts;
using Projects.Contracts;
using SharedKernel;
using TaskManagement.Application.Abstractions;
using TaskManagement.Application.Tasks.Collaboration;
using TaskManagement.Domain.Entities;

namespace TaskManagement.Application.Tasks.Labels;

public sealed record ProjectLabelDto(Guid Id, string Name);

public sealed class ProjectLabelService(
    IProjectLabelRepository labels, ITaskRepository tasks, IProjectsModuleApi projects,
    IIdentityModuleApi identity, ITaskManagementUnitOfWork unitOfWork)
{
    public async Task<Result<IReadOnlyList<ProjectLabelDto>>> ListAsync(Guid projectId, Guid actor, CancellationToken ct)
    {
        var access = await ProjectAccess.RequireAsync(projects, projectId, actor, write: false, ct);
        if (access.IsFailure)
            return ProjectAccess.ToFailure<IReadOnlyList<ProjectLabelDto>>(access);

        var items = await labels.ListAsync(projectId, ct);
        return Result<IReadOnlyList<ProjectLabelDto>>.Success(items.Select(ToDto).ToArray());
    }

    public async Task<Result<ProjectLabelDto>> GetAsync(Guid projectId, Guid actor, Guid id, CancellationToken ct)
    {
        var access = await ProjectAccess.RequireAsync(projects, projectId, actor, write: false, ct);
        if (access.IsFailure)
            return ProjectAccess.ToFailure<ProjectLabelDto>(access);
        var label = await labels.FindAsync(projectId, id, ct);
        return label is null
            ? Result<ProjectLabelDto>.NotFound("Không tìm thấy nhãn trong dự án.")
            : Result<ProjectLabelDto>.Success(ToDto(label));
    }

    public async Task<Result<ProjectLabelDto>> SaveAsync(Guid projectId, Guid actor, Guid? id, string? name, CancellationToken ct)
    {
        var access = await RequireManagerAsync(projectId, actor, ct);
        if (access.IsFailure)
            return ProjectAccess.ToFailure<ProjectLabelDto>(access);

        var normalized = name?.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(normalized) || normalized.Length > ProjectLabel.NameLimit ||
            normalized.Contains(',') || normalized.Any(char.IsControl))
            return Result<ProjectLabelDto>.ValidationFailure("Tên nhãn phải có 1–100 ký tự và không chứa dấu phẩy hoặc ký tự điều khiển.");

        ProjectLabel? label = null;
        if (id is { } labelId)
        {
            label = await labels.FindAsync(projectId, labelId, ct);
            if (label is null)
                return Result<ProjectLabelDto>.NotFound("Không tìm thấy nhãn trong dự án.");
            if (label.Name == normalized)
                return Result<ProjectLabelDto>.Success(ToDto(label));
        }

        if (await labels.ExistsAsync(projectId, normalized, ct))
            return Result<ProjectLabelDto>.Conflict("Tên nhãn đã tồn tại trong dự án.");

        if (label is null)
        {
            label = new ProjectLabel(projectId, normalized);
            labels.Add(label);
        }
        else
        {
            var rewrite = await RewriteTasksAsync(label, normalized, actor, ct);
            if (rewrite.IsFailure)
                return ProjectAccess.ToFailure<ProjectLabelDto>(rewrite);
            label.Rename(normalized);
        }

        var saved = await TaskConcurrency.SaveAsync(unitOfWork, ct);
        return saved.IsSuccess
            ? Result<ProjectLabelDto>.Success(ToDto(label))
            : ProjectAccess.ToFailure<ProjectLabelDto>(saved);
    }

    public async Task<Result> DeleteAsync(Guid projectId, Guid actor, Guid id, CancellationToken ct)
    {
        var access = await RequireManagerAsync(projectId, actor, ct);
        if (access.IsFailure)
            return access;
        var label = await labels.FindAsync(projectId, id, ct);
        if (label is null)
            return Result.NotFound("Không tìm thấy nhãn trong dự án.");

        var rewrite = await RewriteTasksAsync(label, null, actor, ct);
        if (rewrite.IsFailure)
            return rewrite;
        labels.Remove(label);
        return await TaskConcurrency.SaveAsync(unitOfWork, ct);
    }

    public async Task<Result<TaskDto>> SetAssignmentAsync(
        Guid taskId, Guid actor, Guid labelId, int? version, bool assigned, CancellationToken ct)
    {
        var task = await tasks.GetByIdAsync(taskId, ct);
        if (task is null)
            return Result<TaskDto>.NotFound("Không tìm thấy công việc.");
        var access = await ProjectAccess.RequireAsync(projects, task.ProjectId, actor, write: true, ct);
        if (access.IsFailure)
            return ProjectAccess.ToFailure<TaskDto>(access);
        var expected = TaskConcurrency.CheckVersion(task, version);
        if (expected.IsFailure)
            return ProjectAccess.ToFailure<TaskDto>(expected);

        var label = await labels.FindAsync(task.ProjectId, labelId, ct);
        if (label is null)
            return Result<TaskDto>.NotFound("Không tìm thấy nhãn trong dự án của công việc.");

        if (task.Labels.Contains(label.Name, StringComparer.Ordinal) != assigned)
        {
            var previousLabels = task.Labels;
            var next = assigned ? previousLabels.Append(label.Name) : previousLabels.Where(name => name != label.Name);
            var changed = task.ReplaceLabels(next);
            if (changed.IsFailure)
                return ProjectAccess.ToFailure<TaskDto>(changed);
            label.RecordUse();
            unitOfWork.AddAuditEntry(TaskAuditChanges.LabelsChanged(task, actor, previousLabels));
            var saved = await TaskConcurrency.SaveAsync(unitOfWork, ct);
            if (saved.IsFailure)
                return ProjectAccess.ToFailure<TaskDto>(saved);
        }

        var assigneeName = await TaskDtoMapper.GetDisplayNameAsync(identity, task.AssigneeId, ct);
        return Result<TaskDto>.Success(TaskDtoMapper.ToDto(task, assigneeName));
    }

    private async Task<Result> RewriteTasksAsync(ProjectLabel label, string? replacement, Guid actor, CancellationToken ct)
    {
        foreach (var task in await labels.FindTasksAsync(label.ProjectId, label.Name, ct))
        {
            var previousLabels = task.Labels;
            var next = previousLabels.Where(name => name != label.Name);
            var changed = task.ReplaceLabels(replacement is null ? next : next.Append(replacement));
            if (changed.IsFailure)
                return changed;
            unitOfWork.AddAuditEntry(TaskAuditChanges.LabelsChanged(task, actor, previousLabels));
        }

        return Result.Success();
    }

    private Task<Result> RequireManagerAsync(Guid projectId, Guid actor, CancellationToken ct) =>
        ProjectAccess.RequireManagerAsync(projects, projectId, actor, "Chỉ Owner hoặc Admin được quản lý nhãn dự án.", ct);

    private static ProjectLabelDto ToDto(ProjectLabel label) => new(label.Id, label.Name);
}
