using EventBus;
using Microsoft.Extensions.DependencyInjection;
using Notifications.Application.EventHandlers;
using RiskAI.Contracts;
using TaskManagement.Contracts.Events;

namespace Notifications.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddNotificationsApplication(this IServiceCollection services)
    {
        services.AddScoped<IIntegrationEventHandler<TaskAssignedIntegrationEvent>, TaskAssignedNotificationHandler>();
        services.AddScoped<IIntegrationEventHandler<TaskStatusChangedIntegrationEvent>, TaskStatusChangedNotificationHandler>();
        services.AddScoped<IIntegrationEventHandler<TaskDueSoonIntegrationEvent>, TaskDueSoonNotificationHandler>();
        services.AddScoped<IIntegrationEventHandler<TaskHighRiskIntegrationEvent>, TaskHighRiskNotificationHandler>();
        services.AddScoped<HighRiskNotificationPolicy>();
        return services;
    }
}
