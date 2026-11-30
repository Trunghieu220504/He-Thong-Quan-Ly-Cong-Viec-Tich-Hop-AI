using Microsoft.Extensions.DependencyInjection;
using SharedKernel;

namespace EventBus;

/// <summary>
/// Phần dùng chung của hai bus trong tiến trình: gọi lần lượt mọi handler đăng ký cho đúng kiểu sự kiện và
/// gom lỗi của từng handler. Cách xử lý lỗi (bỏ qua hay ném lại) do từng bus quyết định.
/// </summary>
internal static class HandlerInvoker
{
    public static async Task<IReadOnlyList<HandlerFailure>> InvokeAllAsync<TEvent>(
        IServiceProvider services, TEvent @event, CancellationToken cancellationToken)
        where TEvent : IIntegrationEvent
    {
        ArgumentNullException.ThrowIfNull(@event);

        // Chỉ gọi handler đăng ký cho đúng kiểu TEvent; ToArray để không bị ảnh hưởng nếu collection đổi trong lúc chạy.
        var handlers = services.GetServices<IIntegrationEventHandler<TEvent>>().ToArray();
        var failures = new List<HandlerFailure>();

        foreach (var handler in handlers)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                await handler.Handle(@event, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                failures.Add(new HandlerFailure(handler.GetType().FullName ?? handler.GetType().Name, ex));
            }
        }

        return failures;
    }
}

internal readonly record struct HandlerFailure(string Handler, Exception Error);
