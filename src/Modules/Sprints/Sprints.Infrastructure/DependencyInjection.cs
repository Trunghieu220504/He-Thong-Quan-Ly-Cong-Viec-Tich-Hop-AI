using Microsoft.EntityFrameworkCore;
using EventBus;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Sprints.Application.Abstractions;
using Sprints.Infrastructure.Persistence;
using TaskManagement.Contracts;
using TaskManagement.Contracts.Events;
using Sprints.Contracts;

namespace Sprints.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddSprintsInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Default")
            ?? throw new InvalidOperationException("Thiếu ConnectionStrings:Default.");

        services.AddDbContext<SprintsDbContext>(options => options.UseNpgsql(
            connectionString,
            postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", SprintsDbContext.Schema)));
        services.AddScoped<ISprintRepository, SprintRepository>();
        services.AddScoped<ISprintsUnitOfWork>(provider => provider.GetRequiredService<SprintsDbContext>());
        services.AddScoped<ISprintsModuleApi, SprintsModuleApi>();
        services.AddScoped<SprintProgressStore>();
        services.AddScoped<ISprintProgressReadApi>(provider => provider.GetRequiredService<SprintProgressStore>());
        services.AddScoped<ISprintProgressRecorder>(provider => provider.GetRequiredService<SprintProgressStore>());
        services.AddScoped<IIntegrationEventHandler<TaskStatusChangedIntegrationEvent>, SprintProgressEvents>();
        services.AddScoped<IIntegrationEventHandler<TaskDeletedIntegrationEvent>, SprintProgressEvents>();
        if (!bool.TryParse(configuration["Sprints:ProgressSamplingEnabled"], out var enabled) || enabled)
            services.AddHostedService<SprintProgressSampler>();

        return services;
    }
}
