using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Notifications.Application.Abstractions;
using Notifications.Infrastructure.Delivery;
using Notifications.Infrastructure.Email;
using Notifications.Infrastructure.Persistence;

namespace Notifications.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddNotificationsInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Default");

        services.AddDbContext<NotificationsDbContext>(options =>
            options.UseNpgsql(
                connectionString,
                npgsql => npgsql.MigrationsHistoryTable(
                    "__EFMigrationsHistory",
                    NotificationsDbContext.Schema)));

        services.AddScoped<INotificationRepository, NotificationRepository>();
        services.AddScoped<INotificationEmailSender, SmtpNotificationEmailSender>();

        return services;
    }

    public static IServiceCollection AddNotificationDelivery(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<NotificationDeliveryOptions>()
            .Bind(configuration.GetSection(NotificationDeliveryOptions.SectionName))
            .Validate(o => o.PollInterval.TotalMilliseconds is >= 1 and <= uint.MaxValue - 1
                && o.AttemptTimeout.TotalSeconds is >= 1 and <= 60
                && o.InitialRetryDelay.TotalMilliseconds is >= 1 and <= 3_600_000
                && o.MaxAttempts is >= 1 and <= 20 && o.BatchSize is >= 1 and <= 500)
            .ValidateOnStart();
        services.AddSingleton<NotificationDeliveryWorker>();
        services.AddHostedService(provider => provider.GetRequiredService<NotificationDeliveryWorker>());
        return services;
    }
}
