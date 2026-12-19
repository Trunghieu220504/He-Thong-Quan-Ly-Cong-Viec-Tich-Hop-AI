using Application.Abstractions.CQRS;
using SharedKernel;

namespace Identity.Application.Auth.PasswordReset;

public sealed record ResetPasswordCommand(string Email, string Token, string NewPassword) : ICommand<Result>;
