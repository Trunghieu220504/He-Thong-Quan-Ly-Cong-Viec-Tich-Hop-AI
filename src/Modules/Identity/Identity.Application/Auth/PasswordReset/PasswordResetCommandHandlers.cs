using System.Security.Cryptography;
using Application.Abstractions.CQRS;
using FluentValidation;
using Identity.Application.Abstractions;
using Identity.Domain.ValueObjects;
using SharedKernel;

namespace Identity.Application.Auth.PasswordReset;

internal static class PasswordResetValidation
{
    public static bool IsPasswordValid(string? password) =>
        !string.IsNullOrWhiteSpace(password) && password.Length is >= 8 and <= 72;

    public static string CreateToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
}

public sealed class RequestPasswordResetCommandValidator : AbstractValidator<RequestPasswordResetCommand>
{
    public RequestPasswordResetCommandValidator() =>
        RuleFor(x => x.Email).NotEmpty().MaximumLength(254);
}

public sealed class ResetPasswordCommandValidator : AbstractValidator<ResetPasswordCommand>
{
    public ResetPasswordCommandValidator()
    {
        RuleFor(x => x.Email).NotEmpty().MaximumLength(254);
        RuleFor(x => x.Token).NotEmpty();
        RuleFor(x => x.NewPassword)
            .Must(PasswordResetValidation.IsPasswordValid)
            .WithMessage("Mật khẩu phải có từ 8 đến 72 ký tự.");
    }
}

public sealed class RequestPasswordResetCommandHandler(
    IValidator<RequestPasswordResetCommand> validator,
    IUserRepository users,
    IPasswordResetTokenRepository tokens,
    IPasswordResetEmailSender emailSender,
    IIdentityUnitOfWork unitOfWork) : ICommandHandler<RequestPasswordResetCommand, Result>
{
    public async Task<Result> Handle(RequestPasswordResetCommand request, CancellationToken cancellationToken)
    {
        var validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
            return Result.ValidationFailure(string.Join(" ", validation.Errors.Select(x => x.ErrorMessage)));

        var email = TryCreateEmail(request.Email);
        if (email is null) return Result.Success();
        var user = await users.GetByEmailAsync(email, cancellationToken);
        if (user is null) return Result.Success();

        await tokens.InvalidateActiveForUserAsync(user.Id, cancellationToken);
        var rawToken = PasswordResetValidation.CreateToken();
        tokens.Add(Identity.Domain.PasswordResetToken.Create(
            user.Id,
            TokenHash.Compute(rawToken),
            DateTime.UtcNow.AddMinutes(30)));
        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (PasswordResetTokenConcurrencyException)
        {
            return Result.Success();
        }
        await emailSender.SendAsync(user.Id, rawToken, cancellationToken);
        return Result.Success();
    }

    private static Email? TryCreateEmail(string value)
    {
        try { return Email.Create(value); }
        catch (DomainException) { return null; }
    }
}

public sealed class ResetPasswordCommandHandler(
    IValidator<ResetPasswordCommand> validator,
    IUserRepository users,
    IPasswordHasher passwordHasher,
    IPasswordResetTokenRepository tokens,
    IRefreshSessionRepository sessions,
    IIdentityUnitOfWork unitOfWork) : ICommandHandler<ResetPasswordCommand, Result>
{
    private const string InvalidToken = "Mã đặt lại không hợp lệ hoặc đã hết hạn.";

    public async Task<Result> Handle(ResetPasswordCommand request, CancellationToken cancellationToken)
    {
        var validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
            return Result.ValidationFailure(string.Join(" ", validation.Errors.Select(x => x.ErrorMessage)));

        Email email;
        try { email = Email.Create(request.Email); }
        catch (DomainException) { return Result.Failure(InvalidToken); }

        var token = await tokens.GetByTokenHashAsync(TokenHash.Compute(request.Token), cancellationToken);
        var user = await users.GetByEmailAsync(email, cancellationToken);
        if (token is null || user is null || token.UserId != user.Id || !token.IsUsable(DateTime.UtcNow))
            return Result.Failure(InvalidToken);

        user.ChangePassword(PasswordHash.Create(passwordHasher.Hash(request.NewPassword)));
        token.MarkUsed();
        await sessions.RevokeAllForUserAsync(user.Id, cancellationToken);
        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (PasswordResetTokenConcurrencyException)
        {
            return Result.Failure(InvalidToken);
        }
        return Result.Success();
    }
}
