using Dashboard.Application.Reports;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
namespace Dashboard.Application;
public static class DependencyInjection
{
    public static IServiceCollection AddDashboardApplication(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        return services;
    }

    public static IServiceCollection AddWeeklyReportSource(this IServiceCollection services) =>
        services.AddScoped<IWeeklyReportSource, ModuleWeeklyReportSource>();
}
