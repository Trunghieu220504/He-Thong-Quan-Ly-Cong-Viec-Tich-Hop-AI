using TaskManagement.Application.Tasks.Attachments;
using TaskManagement.Infrastructure.Attachments;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TaskManagement.Application.Abstractions;
using TaskManagement.Application.Tasks.Labels;
using TaskManagement.Contracts;
using TaskManagement.Contracts.Events;
using TaskManagement.Infrastructure.Outbox;
using TaskManagement.Infrastructure.Persistence;
using TaskManagement.Infrastructure.Reminders;

namespace TaskManagement.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddTaskManagementInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Default")
            ?? throw new InvalidOperationException("Thiếu ConnectionStrings:Default.");

        services.AddDbContext<TaskManagementDbContext>(o => o.UseNpgsql(
            connectionString,
            npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", TaskManagementDbContext.Schema)));
        services.AddScoped<TaskModuleApi>();
        services.AddScoped<ITaskModuleApi>(sp => sp.GetRequiredService<TaskModuleApi>());
        services.AddScoped<ITaskRiskSnapshotApi>(sp => sp.GetRequiredService<TaskModuleApi>());
        services.AddScoped<ITaskHistoryApi>(sp => sp.GetRequiredService<TaskModuleApi>());
        services.AddScoped<ITaskRepository, TaskRepository>();
        services.AddScoped<IProjectLabelRepository, ProjectLabelRepository>();
        services.AddScoped<ProjectLabelService>();
        services.AddScoped<ITaskCollaborationRepository, TaskCollaborationRepository>();
        services.AddScoped<ITaskManagementUnitOfWork>(sp => sp.GetRequiredService<TaskManagementDbContext>());
        // Cần IStrictIntegrationEventBus (AddInProcessEventBus ở Host) để gửi tức thì sau khi lưu.
        services.AddScoped<IIntegrationEventOutbox, EfIntegrationEventOutbox>();
        AddOutboxProcessor(services, configuration);
        services.Configure<TaskAttachmentStorageOptions>(configuration.GetSection("TaskAttachments"));
        services.AddSingleton<ITaskAttachmentStorage, S3TaskAttachmentStorage>();
        services.AddScoped<ITaskAttachmentRepository, TaskAttachmentRepository>();
        services.AddScoped<TaskAttachmentService>();
        services.AddHostedService<TaskAttachmentCleanup>();
        return services;
    }

    public static IServiceCollection AddTaskDeadlineScanner(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<TaskDeadlineScanOptions>()
            .Bind(configuration.GetSection(TaskDeadlineScanOptions.SectionName))
            .Validate(options => options.Interval > TimeSpan.Zero && options.Interval.TotalMilliseconds <= uint.MaxValue - 1,
                "TaskDeadlineScan:Interval must be between zero (exclusive) and the timer maximum.")
            .ValidateOnStart();
        services.AddHostedService<TaskDeadlineScanner>();
        return services;
    }

    /// <summary>
    /// Bộ xử lý nền gửi lại các sự kiện outbox chưa gửi được. Sự kiện Task mới phải được đăng ký thêm vào
    /// <see cref="OutboxEventRegistry"/> ở đây, nếu không dòng outbox của nó sẽ không gửi lại được.
    /// </summary>
    private static void AddOutboxProcessor(IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<OutboxProcessorOptions>(configuration.GetSection(OutboxProcessorOptions.SectionName));
        services.AddSingleton(new OutboxEventRegistry()
            .Register<TaskAssignedIntegrationEvent>()
            .Register<TaskStatusChangedIntegrationEvent>()
            .Register<TaskDueSoonIntegrationEvent>()
            .Register<TaskDeletedIntegrationEvent>());
        services.AddSingleton<OutboxProcessor>();
        services.AddHostedService(sp => sp.GetRequiredService<OutboxProcessor>());
    }
}
