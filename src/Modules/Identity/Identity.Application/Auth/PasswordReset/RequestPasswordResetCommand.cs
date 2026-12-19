using Application.Abstractions.CQRS;
using SharedKernel;

namespace Identity.Application.Auth.PasswordReset;

public sealed record RequestPasswordResetCommand(string Email) : ICommand<Result>;
