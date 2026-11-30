using Microsoft.Extensions.DependencyInjection;

namespace EventBus.Tests;

public class StrictInProcessIntegrationEventBusTests
{
    private static StrictInProcessIntegrationEventBus CreateBus(Action<IServiceCollection> configure)
    {
        var services = new ServiceCollection();
        configure(services);
        return new StrictInProcessIntegrationEventBus(services.BuildServiceProvider());
    }

    private static SampleEvent NewEvent() => new(Guid.NewGuid(), "test");

    [Fact]
    public async Task Publish_MoiHandlerThanhCong_KhongNemLoi()
    {
        var calls = new List<string>();
        var bus = CreateBus(s =>
        {
            s.AddSingleton<IIntegrationEventHandler<SampleEvent>>(new RecordingHandler<SampleEvent>("A", calls));
            s.AddSingleton<IIntegrationEventHandler<SampleEvent>>(new RecordingHandler<SampleEvent>("B", calls));
        });

        await bus.PublishAsync(NewEvent());

        Assert.Equal(["A", "B"], calls);
    }

    [Fact]
    public async Task Publish_KhongCoHandler_KhongNemLoi()
    {
        var bus = CreateBus(_ => { });

        await bus.PublishAsync(NewEvent());
    }

    [Fact]
    public async Task Publish_HandlerLoi_ChayHetHandlerRoiNemAggregateException()
    {
        var calls = new List<string>();
        var boom = new InvalidOperationException("boom");
        var bus = CreateBus(s =>
        {
            s.AddSingleton<IIntegrationEventHandler<SampleEvent>>(new RecordingHandler<SampleEvent>("A", calls));
            s.AddSingleton<IIntegrationEventHandler<SampleEvent>>(new ThrowingHandler<SampleEvent>(boom, calls));
            s.AddSingleton<IIntegrationEventHandler<SampleEvent>>(new RecordingHandler<SampleEvent>("C", calls));
        });

        var ex = await Assert.ThrowsAsync<AggregateException>(() => bus.PublishAsync(NewEvent()));

        // Handler lỗi không chặn handler sau nó, và lỗi gốc được giữ lại để ghi vào outbox.
        Assert.Equal(["A", "throwing", "C"], calls);
        Assert.Same(boom, Assert.Single(ex.InnerExceptions));
        Assert.Contains(nameof(SampleEvent), ex.Message);
    }

    [Fact]
    public async Task Publish_NhieuHandlerLoi_GomTatCaLoi()
    {
        var calls = new List<string>();
        var bus = CreateBus(s =>
        {
            s.AddSingleton<IIntegrationEventHandler<SampleEvent>>(
                new ThrowingHandler<SampleEvent>(new InvalidOperationException("một"), calls));
            s.AddSingleton<IIntegrationEventHandler<SampleEvent>>(
                new ThrowingHandler<SampleEvent>(new TimeoutException("hai"), calls));
        });

        var ex = await Assert.ThrowsAsync<AggregateException>(() => bus.PublishAsync(NewEvent()));

        Assert.Equal(2, ex.InnerExceptions.Count);
    }

    [Fact]
    public async Task Publish_TokenDaBiHuy_NemOperationCanceled_KhongPhaiAggregateException()
    {
        var calls = new List<string>();
        var bus = CreateBus(s =>
            s.AddSingleton<IIntegrationEventHandler<SampleEvent>>(new RecordingHandler<SampleEvent>("A", calls)));
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => bus.PublishAsync(NewEvent(), cts.Token));

        Assert.Empty(calls);
    }
}
