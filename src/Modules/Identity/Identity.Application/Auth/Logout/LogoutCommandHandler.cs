using Application.Abstractions.CQRS;
using Identity.Application.Abstractions;
using SharedKernel;

namespace Identity.Application.Auth.Logout;

public sealed class LogoutCommandHandler(
    IJwtTokenGenerator tokenGenerator,
    IRefreshSessionRepository sessions,
    IIdentityUnitOfWork unitOfWork) : ICommandHandler<LogoutCommand, Result>
{
    public async Task<Result> Handle(LogoutCommand request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.RefreshToken))
            return Result.ValidationFailure("Refresh token không được để trống.");

        var claims = tokenGenerator.ValidateRefreshToken(request.RefreshToken);
        if (claims is null)
            return Result.Success();

        var session = await sessions.GetByTokenHashAsync(TokenHash.Compute(request.RefreshToken), cancellationToken);
        session?.Revoke();
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }
}
