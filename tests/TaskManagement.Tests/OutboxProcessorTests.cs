using EventBus;
using Infrastructure.Persistence.Outbox;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SharedKernel;
using TaskManagement.Contracts.Events;
using TaskManagement.Infrastructure;
using TaskManagement.Infrastructure.Outbox;
using TaskManagement.Infrastructure.Persistence;

namespace TaskManagement.Tests;

/// <summary>
/// Bộ xử lý nền outbox trên SQLite: gửi lại dòng chưa xử lý, ghi nhận lỗi handler, chờ trước khi thử lại,
/// dừng sau MaxAttempts và không để một dòng lỗi chặn các dòng khác.
/// </summary>
public sealed class OutboxProcessorTests
{
    private static readonly DateTime Start = new(2026, 11, 30, 8, 0, 0, DateTimeKind.Utc);

    private static TaskAssignedIntegrationEvent NewAssigned() => new(
        Guid.NewGuid(), Start, Guid.NewGuid(), Guid.NewGuid(), "Viết báo cáo", Guid.NewGuid(), null, Guid.NewGuid());

    [Fact]
    public async Task Due_unprocessed_row_is_published_and_marked_processed()
    {
        await using var h = await Harness.CreateAsync();
        var e = NewAssigned();
        await h.SeedAsync(e, Start);
        h.Clock.Advance(TimeSpan.FromMinutes(1));

        var delivered = await h.Processor.ProcessPendingAsync(CancellationToken.None);

        Assert.Equal(1, delivered);
        Assert.Equal(e, Assert.Single(h.Handler.Received));
        var row = await h.SingleRowAsync();
        Assert.Equal(h.Clock.GetUtcNow().UtcDateTime, row.ProcessedAtUtc);
        Assert.Equal(0, row.FailedAttempts);
    }

    [Fact]
    public async Task Row_newer_than_retry_delay_is_left_for_the_inline_dispatch()
    {
        await using var h = await Harness.CreateAsync();
        await h.SeedAsync(NewAssigned(), Start);
        h.Clock.Advance(TimeSpan.FromSeconds(29)); // RetryDelay = 30s

        Assert.Equal(0, await h.Processor.ProcessPendingAsync(CancellationToken.None));

        Assert.Empty(h.Handler.Received);
        Assert.Null((await h.SingleRowAsync()).ProcessedAtUtc);
    }

    [Fact]
    public async Task Already_processed_row_is_not_published_again()
    {
        await using var h = await Harness.CreateAsync();
        await h.SeedAsync(NewAssigned(), Start, processed: true);
        h.Clock.Advance(TimeSpan.FromHours(1));

        Assert.Equal(0, await h.Processor.ProcessPendingAsync(CancellationToken.None));

        Assert.Empty(h.Handler.Received);
    }

    [Fact]
    public async Task Handler_failure_is_recorded_then_retried_after_delay_and_succeeds()
    {
        await using var h = await Harness.CreateAsync();
        await h.SeedAsync(NewAssigned(), Start);
        h.Clock.Advance(TimeSpan.FromMinutes(1));
        h.Handler.Failure = new InvalidOperationException("mất kết nối thông báo");

        Assert.Equal(0, await h.Processor.ProcessPendingAsync(CancellationToken.None));

        var failed = await h.SingleRowAsync();
        Assert.Null(failed.ProcessedAtUtc);
        Assert.Equal(1, failed.FailedAttempts);
        Assert.Equal(h.Clock.GetUtcNow().UtcDateTime, failed.LastAttemptAtUtc);
        Assert.Contains("mất kết nối thông báo", failed.LastError);

        // Chưa hết RetryDelay kể từ lần thử cuối: không thử lại dù handler đã khỏe.
        h.Handler.Failure = null;
        h.Clock.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(0, await h.Processor.ProcessPendingAsync(CancellationToken.None));
        Assert.Equal(1, h.Handler.Calls);

        h.Clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(1, await h.Processor.ProcessPendingAsync(CancellationToken.None));

        var recovered = await h.SingleRowAsync();
        Assert.NotNull(recovered.ProcessedAtUtc);
        Assert.Null(recovered.LastError);
        Assert.Equal(1, recovered.FailedAttempts); // lịch sử số lần lỗi được giữ lại
    }

    [Fact]
    public async Task Row_failing_max_attempts_times_is_no_longer_retried_but_keeps_last_error()
    {
        await using var h = await Harness.CreateAsync(o => o.MaxAttempts = 3);
        await h.SeedAsync(NewAssigned(), Start);
        h.Handler.Failure = new InvalidOperationException("luôn lỗi");

        for (var i = 0; i < 6; i++)
        {
            h.Clock.Advance(TimeSpan.FromMinutes(1));
            await h.Processor.ProcessPendingAsync(CancellationToken.None);
        }

        Assert.Equal(3, h.Handler.Calls);
        var row = await h.SingleRowAsync();
        Assert.Null(row.ProcessedAtUtc);
        Assert.Equal(3, row.FailedAttempts);
        Assert.Contains("luôn lỗi", row.LastError);
    }

    [Fact]
    public async Task Unregistered_event_type_is_recorded_as_failure_and_does_not_block_other_rows()
    {
        await using var h = await Harness.CreateAsync();
        var good = NewAssigned();
        await h.SeedAsync(new UnknownEvent(Guid.NewGuid()), Start);
        await h.SeedAsync(good, Start.AddSeconds(1));
        h.Clock.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(1, await h.Processor.ProcessPendingAsync(CancellationToken.None));

        Assert.Equal(good, Assert.Single(h.Handler.Received));
        await using var scope = h.Provider.CreateAsyncScope();
        var rows = await scope.ServiceProvider.GetRequiredService<TaskManagementDbContext>()
            .OutboxMessages.OrderBy(m => m.OccurredAtUtc).ToListAsync();
        Assert.Equal(1, rows[0].FailedAttempts);
        Assert.Contains("chưa được đăng ký", rows[0].LastError);
        Assert.NotNull(rows[1].ProcessedAtUtc);
    }

    [Fact]
    public async Task Oldest_rows_are_processed_first_and_limited_by_batch_size()
    {
        await using var h = await Harness.CreateAsync(o => o.BatchSize = 2);
        var first = NewAssigned();
        var second = NewAssigned();
        var third = NewAssigned();
        await h.SeedAsync(third, Start.AddSeconds(3));
        await h.SeedAsync(first, Start.AddSeconds(1));
        await h.SeedAsync(second, Start.AddSeconds(2));
        h.Clock.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(2, await h.Processor.ProcessPendingAsync(CancellationToken.None));
        Assert.Equal([first, second], h.Handler.Received);

        Assert.Equal(1, await h.Processor.ProcessPendingAsync(CancellationToken.None));
        Assert.Equal([first, second, third], h.Handler.Received);
    }

    [Fact]
    public async Task Background_service_picks_up_pending_rows_on_its_own()
    {
        await using var h = await Harness.CreateAsync(o =>
        {
            o.PollInterval = TimeSpan.FromMilliseconds(20);
            o.RetryDelay = TimeSpan.Zero;
        }, useSystemClock: true);
        await h.SeedAsync(NewAssigned(), DateTime.UtcNow.AddMinutes(-1));
        var service = h.Provider.GetServices<IHostedService>().OfType<OutboxProcessor>().Single();

        await service.StartAsync(CancellationToken.None);
        try
        {
            await h.WaitUntilAsync(async () => (await h.SingleRowAsync()).ProcessedAtUtc is not null);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }

        Assert.Single(h.Handler.Received);
    }

    [Fact]
    public async Task Background_service_does_nothing_when_disabled()
    {
        await using var h = await Harness.CreateAsync(o =>
        {
            o.Enabled = false;
            o.PollInterval = TimeSpan.FromMilliseconds(20);
            o.RetryDelay = TimeSpan.Zero;
        }, useSystemClock: true);
        await h.SeedAsync(NewAssigned(), DateTime.UtcNow.AddMinutes(-1));
        var service = h.Provider.GetServices<IHostedService>().OfType<OutboxProcessor>().Single();

        await service.StartAsync(CancellationToken.None);
        await Task.Delay(200);
        await service.StopAsync(CancellationToken.None);

        Assert.Empty(h.Handler.Received);
        Assert.Null((await h.SingleRowAsync()).ProcessedAtUtc);
    }

    [Fact]
    public void Every_task_integration_event_is_registered_for_retry()
    {
        // Thêm sự kiện mới vào TaskManagement.Contracts.Events mà quên đăng ký thì dòng outbox của nó không gửi lại được.
        var eventTypes = typeof(TaskAssignedIntegrationEvent).Assembly.GetTypes()
            .Where(t => t is { IsAbstract: false, IsInterface: false } && typeof(IIntegrationEvent).IsAssignableFrom(t))
            .Select(t => t.FullName!)
            .ToArray();
        var registry = new Harness.RegistryProbe().Registry;

        Assert.NotEmpty(eventTypes);
        Assert.All(eventTypes, name => Assert.Contains(name, registry.RegisteredTypes));
    }

    private sealed record UnknownEvent(Guid EventId) : IIntegrationEvent;

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = new(Start);
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed class ControllableHandler : IIntegrationEventHandler<TaskAssignedIntegrationEvent>
    {
        public List<TaskAssignedIntegrationEvent> Received { get; } = [];
        public int Calls { get; private set; }
        public Exception? Failure { get; set; }

        public Task Handle(TaskAssignedIntegrationEvent @event, CancellationToken cancellationToken)
        {
            Calls++;
            if (Failure is not null) throw Failure;
            Received.Add(@event);
            return Task.CompletedTask;
        }
    }

    private sealed class Harness : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;

        private Harness(SqliteConnection connection, ServiceProvider provider, ManualClock clock, ControllableHandler handler)
        {
            _connection = connection;
            Provider = provider;
            Clock = clock;
            Handler = handler;
        }

        public ServiceProvider Provider { get; }
        public ManualClock Clock { get; }
        public ControllableHandler Handler { get; }
        public OutboxProcessor Processor => Provider.GetRequiredService<OutboxProcessor>();

        public static async Task<Harness> CreateAsync(
            Action<OutboxProcessorOptions>? configure = null, bool useSystemClock = false)
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var clock = new ManualClock();
            var handler = new ControllableHandler();

            var options = new Dictionary<string, string?> { ["ConnectionStrings:Default"] = "Host=unused" };
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(options).Build();

            var services = new ServiceCollection();
            services.AddLogging();
            services.AddTaskManagementInfrastructure(configuration);
            services.Configure<OutboxProcessorOptions>(o =>
            {
                o.RetryDelay = TimeSpan.FromSeconds(30);
                configure?.Invoke(o);
            });
            // Thay DbContext Postgres bằng SQLite trong bộ nhớ dùng chung một kết nối cho mọi scope.
            services.AddScoped(_ => new TaskManagementDbContext(new DbContextOptionsBuilder<TaskManagementDbContext>()
                .UseSqlite(connection).Options));
            services.AddInProcessEventBus();
            services.AddSingleton<IIntegrationEventHandler<TaskAssignedIntegrationEvent>>(handler);
            if (!useSystemClock) services.AddSingleton<TimeProvider>(clock);

            var provider = services.BuildServiceProvider();
            await using (var scope = provider.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<TaskManagementDbContext>().Database.EnsureCreatedAsync();
            }
            return new Harness(connection, provider, clock, handler);
        }

        public async Task SeedAsync<TEvent>(TEvent @event, DateTime occurredAtUtc, bool processed = false)
            where TEvent : IIntegrationEvent
        {
            await using var scope = Provider.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<TaskManagementDbContext>();
            var message = OutboxMessage.Create(@event, occurredAtUtc);
            if (processed) message.MarkProcessed(occurredAtUtc);
            db.OutboxMessages.Add(message);
            await db.SaveChangesAsync();
        }

        public async Task<OutboxMessage> SingleRowAsync()
        {
            await using var scope = Provider.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<TaskManagementDbContext>();
            return await db.OutboxMessages.AsNoTracking().SingleAsync();
        }

        public async Task WaitUntilAsync(Func<Task<bool>> condition)
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (!await condition())
            {
                if (DateTime.UtcNow > deadline) throw new TimeoutException("Điều kiện không đạt trong 10 giây.");
                await Task.Delay(25);
            }
        }

        public async ValueTask DisposeAsync()
        {
            await Provider.DisposeAsync();
            await _connection.DisposeAsync();
        }

        /// <summary>Lấy <see cref="OutboxEventRegistry"/> đã đăng ký bởi <c>AddTaskManagementInfrastructure</c>.</summary>
        public sealed class RegistryProbe
        {
            public OutboxEventRegistry Registry { get; } = Resolve();

            private static OutboxEventRegistry Resolve()
            {
                var configuration = new ConfigurationBuilder().AddInMemoryCollection(
                    new Dictionary<string, string?> { ["ConnectionStrings:Default"] = "Host=unused" }).Build();
                var services = new ServiceCollection();
                services.AddLogging();
                services.AddTaskManagementInfrastructure(configuration);
                using var provider = services.BuildServiceProvider();
                return provider.GetRequiredService<OutboxEventRegistry>();
            }
        }
    }
}
