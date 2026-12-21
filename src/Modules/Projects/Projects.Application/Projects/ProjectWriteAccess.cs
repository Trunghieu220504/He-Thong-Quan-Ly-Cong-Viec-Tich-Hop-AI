using Projects.Application.Abstractions;
using Projects.Domain.Entities;
using Projects.Domain.Enums;
using SharedKernel;

namespace Projects.Application.Projects;

internal static class ProjectWriteAccess
{
    public static ProjectRole? RoleOf(Project project, Guid actorId) =>
        project.Members.FirstOrDefault(member => member.UserId == actorId)?.Role;

    public static bool IsManager(ProjectRole? role) => role is ProjectRole.Owner or ProjectRole.Admin;

    public static bool CanManageMember(ProjectRole? actor, ProjectRole? current, ProjectRole? requested) =>
        current != ProjectRole.Owner && requested != ProjectRole.Owner
        && (actor == ProjectRole.Owner
            || (actor == ProjectRole.Admin && current != ProjectRole.Admin && requested != ProjectRole.Admin));

    public static async Task<Result> SaveAsync(IProjectsUnitOfWork unitOfWork, CancellationToken ct)
    {
        try
        {
            await unitOfWork.SaveChangesAsync(ct);
            return Result.Success();
        }
        catch (ProjectConcurrencyException ex)
        {
            return Result.Conflict(ex.Message);
        }
        catch (DuplicateMemberException ex)
        {
            return Result.Conflict(ex.Message);
        }
    }
}
