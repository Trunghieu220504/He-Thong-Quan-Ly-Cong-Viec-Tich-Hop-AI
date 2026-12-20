using Application.Abstractions.CQRS;
using FluentValidation;
using Identity.Contracts;
using Projects.Application.Abstractions;
using SharedKernel;

namespace Projects.Application.Projects.AddMember;

public sealed class AddMemberCommandHandler(
    IValidator<AddMemberCommand> validator,
    IIdentityModuleApi identity,
    IProjectRepository projects,
    IProjectsUnitOfWork unitOfWork)
    : ICommandHandler<AddMemberCommand, Result<Guid>>
{
    public async Task<Result<Guid>> Handle(AddMemberCommand request, CancellationToken cancellationToken)
    {
        var validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
            return Result<Guid>.ValidationFailure(string.Join(", ", validation.Errors.Select(e => e.ErrorMessage)));

        var project = await projects.GetByIdAsync(request.ProjectId, cancellationToken);
        if (project is null)
            return Result<Guid>.NotFound("Không tìm thấy dự án.");

        AddMemberCommandValidator.TryParseAssignableRole(request.Role, out var role);
        if (!ProjectWriteAccess.CanManageMember(ProjectWriteAccess.RoleOf(project, request.ActorId), null, role))
            return Result<Guid>.Forbidden("Bạn không có quyền cấp vai trò này.");
        if (project.ArchivedAt.HasValue)
            return Result<Guid>.Conflict("Dự án đã lưu trữ.");

        var userId = request.UserId.GetValueOrDefault();
        if (userId == Guid.Empty)
            userId = (await identity.FindUserIdByEmailAsync(request.Email!, cancellationToken)).GetValueOrDefault();
        else if (!await identity.UserExistsAsync(userId, cancellationToken))
            userId = Guid.Empty;
        if (userId == Guid.Empty)
            return Result<Guid>.NotFound("Người dùng cần thêm không tồn tại.");

        var added = project.AddMember(userId, role);
        if (added.IsFailure)
            return Result<Guid>.Conflict(added.Error!);

        var saved = await ProjectWriteAccess.SaveAsync(unitOfWork, cancellationToken);
        return saved.IsSuccess ? Result<Guid>.Success(userId) : Result<Guid>.Conflict(saved.Error!);
    }
}
