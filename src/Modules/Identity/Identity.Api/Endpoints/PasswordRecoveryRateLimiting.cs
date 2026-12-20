using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Identity.Api.Endpoints;

public static class PasswordRecoveryRateLimiting
{
    internal const string RequestPolicy = "PasswordRecoveryRequest";
    internal const string ConfirmPolicy = "PasswordRecoveryConfirm";

    public static IServiceCollection AddPasswordRecoveryRateLimiting(this IServiceCollection services) =>
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(RequestPolicy, context => LimitByAddress(context, 5));
            options.AddPolicy(ConfirmPolicy, context => LimitByAddress(context, 10));
        });

    private static RateLimitPartition<string> LimitByAddress(HttpContext context, int permitLimit)
    {
        var address = context.Connection.RemoteIpAddress;
        if (address?.IsIPv4MappedToIPv6 == true)
            address = address.MapToIPv4();

        return RateLimitPartition.GetFixedWindowLimiter(
            address?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permitLimit,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            });
    }
}
