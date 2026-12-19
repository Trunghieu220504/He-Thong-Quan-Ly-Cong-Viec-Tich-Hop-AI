using Application.Abstractions.CQRS;
using SharedKernel;

namespace Identity.Application.Auth.Logout;

public sealed record LogoutCommand(string RefreshToken) : ICommand<Result>;
