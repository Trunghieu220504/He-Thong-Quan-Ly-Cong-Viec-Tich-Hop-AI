using Projects.Contracts;
using SharedKernel;

namespace TaskManagement.Application.Tasks;

/// <summary>Kiểm tra quyền theo vai trò trong dự án, chỉ qua <see cref="IProjectsModuleApi"/>.</summary>
internal static class ProjectAccess
{
    private const string Viewer = "Viewer";
    private const string Owner = "Owner";
    private const string Admin = "Admin";

    /// <summary>Thành viên bất kỳ được xem; ghi (tạo/sửa) yêu cầu vai trò khác Viewer.</summary>
    public static async Task<Result> RequireAsync(
        IProjectsModuleApi projects, Guid projectId, Guid userId, bool write, CancellationToken cancellationToken)
    {
        var role = await projects.GetMemberRoleAsync(projectId, userId, cancellationToken);
        if (role is null)
            return await NotMemberAsync(projects, projectId, cancellationToken);

        if (write && string.Equals(role, Viewer, StringComparison.OrdinalIgnoreCase))
            return Result.Forbidden("Vai trò Viewer chỉ được xem công việc, không được tạo hoặc chỉnh sửa.");

        if (write && !await projects.IsProjectActiveAsync(projectId, cancellationToken))
            return Result.Conflict("Dự án đã lưu trữ.");

        return Result.Success();
    }

    /// <summary>Thao tác quản trị (vd. xóa công việc) chỉ dành cho Owner hoặc Admin của dự án.</summary>
    public static async Task<Result> RequireManagerAsync(
        IProjectsModuleApi projects, Guid projectId, Guid userId, string deniedMessage, CancellationToken cancellationToken)
    {
        var role = await projects.GetMemberRoleAsync(projectId, userId, cancellationToken);
        if (role is null)
            return await NotMemberAsync(projects, projectId, cancellationToken);

        var isManager = string.Equals(role, Owner, StringComparison.OrdinalIgnoreCase)
            || string.Equals(role, Admin, StringComparison.OrdinalIgnoreCase);

        if (!isManager) return Result.Forbidden(deniedMessage);
        return await projects.IsProjectActiveAsync(projectId, cancellationToken)
            ? Result.Success() : Result.Conflict("Dự án đã lưu trữ.");
    }

    private static async Task<Result> NotMemberAsync(
        IProjectsModuleApi projects, Guid projectId, CancellationToken cancellationToken) =>
        await projects.ProjectExistsAsync(projectId, cancellationToken)
            ? Result.Forbidden("Bạn không phải thành viên của dự án này.")
            : Result.NotFound("Không tìm thấy dự án.");

    /// <summary>Người được giao phải là thành viên của chính dự án chứa công việc.</summary>
    public static async Task<Result> RequireAssigneeIsMemberAsync(
        IProjectsModuleApi projects, Guid projectId, Guid assigneeId, CancellationToken cancellationToken)
    {
        var role = await projects.GetMemberRoleAsync(projectId, assigneeId, cancellationToken);
        return role is null
            ? Result.ValidationFailure("Người được giao phải là thành viên của dự án.")
            : Result.Success();
    }

    public static Result<T> ToFailure<T>(Result failure) => failure.ErrorType switch
    {
        ErrorType.NotFound => Result<T>.NotFound(failure.Error!),
        ErrorType.Forbidden => Result<T>.Forbidden(failure.Error!),
        ErrorType.Conflict => Result<T>.Conflict(failure.Error!),
        _ => Result<T>.ValidationFailure(failure.Error!)
    };
}
