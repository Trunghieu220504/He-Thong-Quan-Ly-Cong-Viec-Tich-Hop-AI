using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace EventBus;

public static class DependencyInjection
{
    /// <summary>
    /// Đăng ký bus chạy trong tiến trình (Scoped):
    /// <see cref="IIntegrationEventBus"/> bỏ qua lỗi handler, <see cref="IStrictIntegrationEventBus"/> báo lỗi
    /// handler cho Outbox. Dùng TryAdd nên nếu bản cài đặt khác đăng ký trước thì bản đó được giữ lại.
    /// </summary>
    public static IServiceCollection AddInProcessEventBus(this IServiceCollection services)
    {
        services.TryAddScoped<IIntegrationEventBus, InProcessIntegrationEventBus>();
        services.TryAddScoped<IStrictIntegrationEventBus, StrictInProcessIntegrationEventBus>();
        return services;
    }
}
