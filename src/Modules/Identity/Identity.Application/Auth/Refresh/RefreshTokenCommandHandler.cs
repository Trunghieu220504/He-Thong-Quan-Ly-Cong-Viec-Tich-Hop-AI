using Application.Abstractions.CQRS;
using Identity.Application.Abstractions;
using SharedKernel;
using Identity.Domain;
using Identity.Application.Auth;

namespace Identity.Application.Auth.Refresh;

public sealed class RefreshTokenCommandHandler(
    IUserRepository users,
    IJwtTokenGenerator tokenGenerator,
    IRefreshSessionRepository sessions,
    IIdentityUnitOfWork unitOfWork)
    : ICommandHandler<RefreshTokenCommand, Result<AuthTokens>>
{
    private const string InvalidToken = "Refresh token không hợp lệ hoặc đã hết hạn.";

    public async Task<Result<AuthTokens>> Handle(RefreshTokenCommand request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.RefreshToken))
            return Result<AuthTokens>.ValidationFailure("Refresh token không được để trống.");

        var claims = tokenGenerator.ValidateRefreshToken(request.RefreshToken);
        if (claims is null)
            return Result<AuthTokens>.Failure(InvalidToken);

        var session = await sessions.GetByTokenHashAsync(TokenHash.Compute(request.RefreshToken), cancellationToken);
        if (session is null || !session.IsActive(DateTime.UtcNow))
        {
            if (session is not null)
                await sessions.RevokeAllForUserAsync(session.UserId, cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            return Result<AuthTokens>.Failure(InvalidToken);
        }

        var user = await users.GetByIdAsync(claims.UserId, cancellationToken);
        if (user is null)
            return Result<AuthTokens>.Failure(InvalidToken);

        var tokens = tokenGenerator.Generate(user);
        var nextClaims = tokenGenerator.ValidateRefreshToken(tokens.RefreshToken);
        if (nextClaims is null)
            return Result<AuthTokens>.Failure(InvalidToken);

        var next = RefreshSession.Create(user.Id, TokenHash.Compute(tokens.RefreshToken), nextClaims.ExpiresAtUtc);
        session.Revoke(next.Id);
        sessions.Add(next);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<AuthTokens>.Success(tokens);
    }
}
