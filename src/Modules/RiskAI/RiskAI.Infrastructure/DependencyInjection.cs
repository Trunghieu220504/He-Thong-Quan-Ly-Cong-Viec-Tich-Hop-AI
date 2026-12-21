using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using RiskAI.Application.Scanning;
using RiskAI.Contracts;
using RiskAI.Infrastructure.Persistence;
using RiskAI.Infrastructure.Scanning;

namespace RiskAI.Infrastructure;

public static class DependencyInjection
{
    /// <summary>
    /// Đăng ký client gọi ai-service. RiskAI không tự đăng ký ITaskModuleApi/IProjectsModuleApi:
    /// hai interface này do module TaskManagement và Projects cung cấp, thiếu thì Host báo lỗi DI ngay khi khởi động.
    /// </summary>
    public static IServiceCollection AddRiskAIInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Default")
            ?? throw new InvalidOperationException("Thiếu ConnectionStrings:Default.");
        services.AddDbContextFactory<RiskAiDbContext>(options => options.UseNpgsql(connectionString,
            npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", RiskAiDbContext.Schema)));
        services.AddSingleton<TaskRiskStore>();
        services.AddSingleton<IRiskAlertState>(sp => sp.GetRequiredService<TaskRiskStore>());
        services.AddSingleton<IRiskReportReadApi>(sp => sp.GetRequiredService<TaskRiskStore>());

        services.AddOptions<AiServiceOptions>()
            .Bind(configuration.GetSection(AiServiceOptions.SectionName))
            .Validate(o => Uri.TryCreate(o.BaseUrl, UriKind.Absolute, out _), "AiService:BaseUrl phải là URL tuyệt đối.")
            .Validate(o => o.TimeoutSeconds is > 0 and <= 60, "AiService:TimeoutSeconds phải trong khoảng 1–60.")
            .ValidateOnStart();

        services.AddHttpClient<IRiskAiClient, HttpRiskAiClient>((sp, client) =>
        {
            var options = sp.GetRequiredService<IOptions<AiServiceOptions>>().Value;
            client.BaseAddress = new Uri(options.BaseUrl.TrimEnd('/') + "/");
            client.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
        });

        return services;
    }

    public static IServiceCollection AddTaskRiskScanning(this IServiceCollection services, IConfiguration configuration) =>
        services.AddRiskScanning<TaskRiskSnapshotSource, ApprovedRiskPredictor>(configuration);

    public static IServiceCollection AddRiskScanning<TTasks, TPredictor>(this IServiceCollection services,
        IConfiguration configuration)
        where TTasks : class, IRiskScanTasks
        where TPredictor : class, IApprovedRiskPredictor
    {
        services.AddOptions<RiskScanWorkerOptions>().Bind(configuration.GetSection("RiskScan"))
            .Validate(o => o.Interval.TotalMilliseconds is >= 1 and <= uint.MaxValue - 1,
                "RiskScan:Interval must fit a periodic timer.")
            .Validate(o => o.Scan.PageSize is >= 1 and <= 1000 && o.Scan.MaxConcurrency is >= 1 and <= 16
                && o.Scan.PredictionTimeout.TotalMilliseconds is >= 1 and <= 60000
                && o.Scan.AlertCooldown >= TimeSpan.Zero, "RiskScan:Scan limits are invalid.")
            .ValidateOnStart();
        services.AddScoped<IRiskScanTasks, TTasks>();
        services.AddScoped<IApprovedRiskPredictor, TPredictor>();
        services.AddSingleton<IRiskAssessmentWriter>(sp => sp.GetRequiredService<TaskRiskStore>());
        services.AddScoped<RiskScanner>();
        services.AddScoped<RiskOutboxDispatcher>();
        services.AddHostedService<RiskScanWorker>();
        return services;
    }
}
