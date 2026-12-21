using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Identity.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Notifications.Infrastructure.Persistence;
using Projects.Infrastructure.Persistence;
using RiskAI.Infrastructure.Persistence;
using Sprints.Infrastructure.Persistence;
using TaskManagement.Infrastructure.Persistence;

namespace Api.Tests;

internal class WorkflowApiFactory : WebApplicationFactory<Program>
{
    private readonly List<SqliteConnection> _connections = [];
    private readonly string? _postgres = CreateTestConnectionString();
    private readonly Uri? _aiService;
    private readonly int? _smtpPort;
    public bool UsesPostgres => _postgres is not null;
    public string? MailHogUrl { get; } = Environment.GetEnvironmentVariable("WORKFLOW_TEST_MAILHOG_URL");

    public WorkflowApiFactory(Uri? aiService = null, int? smtpPort = null)
    {
        _aiService = aiService;
        _smtpPort = smtpPort;
        UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        // Minimal hosting reads the JWT and database settings before Build().
        var settings = new Dictionary<string, string?>
        {
            ["Jwt:SecretKey"] = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"),
            ["ConnectionStrings:Default"] = _postgres ?? "Host=unused",
            ["Database:MigrateOnStartup"] = UsesPostgres.ToString(),
            ["Outbox:Processor:Enabled"] = "false",
            ["Outbox:Processor:RetryDelay"] = "00:00:00",
            ["TaskDeadlineScan:Enabled"] = "false",
            ["NotificationDelivery:Enabled"] = "false",
            ["NotificationDelivery:InitialRetryDelay"] = "00:00:00.001",
            ["Smtp:Host"] = "127.0.0.1",
            ["Smtp:Port"] = _smtpPort?.ToString() ?? Environment.GetEnvironmentVariable("WORKFLOW_TEST_SMTP_PORT") ?? "1"
        };
        settings["Sprints:ProgressSamplingEnabled"] = "false";
        if (_aiService is not null)
        {
            settings["AiService:BaseUrl"] = _aiService.AbsoluteUri;
            settings["AiService:TimeoutSeconds"] = "1";
        }

        builder.ConfigureHostConfiguration(config => config.AddInMemoryCollection(settings));
        return base.CreateHost(builder);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseContentRoot(FindApiRoot());
        if (UsesPostgres)
            return;

        builder.ConfigureServices(services =>
        {
            RegisterSqlite<IdentityDbContext>(services, options => new IdentityDbContext(options));
            RegisterSqlite<ProjectsDbContext>(services, options => new ProjectsDbContext(options));
            RegisterSqlite<TaskManagementDbContext>(services, options => new TaskManagementDbContext(options));
            RegisterSqlite<SprintsDbContext>(services, options => new SprintsDbContext(options));
            RegisterSqlite<NotificationsDbContext>(services, options => new NotificationsDbContext(options));
            var riskConnection = new SqliteConnection("Data Source=:memory:");
            _connections.Add(riskConnection);
            riskConnection.Open();
            var riskOptions = new DbContextOptionsBuilder<RiskAiDbContext>().UseSqlite(riskConnection).Options;
            using var risk = new RiskAiDbContext(riskOptions);
            risk.Database.EnsureCreated();
            services.AddSingleton<IDbContextFactory<RiskAiDbContext>>(new RiskContextFactory(riskOptions));
        });
    }

    private void RegisterSqlite<T>(IServiceCollection services, Func<DbContextOptions<T>, T> create) where T : DbContext
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        _connections.Add(connection);
        connection.Open();
        var options = new DbContextOptionsBuilder<T>().UseSqlite(connection).Options;
        using var db = create(options);
        db.Database.EnsureCreated();
        services.AddScoped(_ => create(options));
    }

    public static async Task<Guid> LoginAsync(HttpClient client, string email)
    {
        const string password = "Local.Test-Password123";
        using var register = await client.PostAsJsonAsync("/api/auth/register", new { email, password, displayName = "Tester" });
        Assert.Equal(HttpStatusCode.Created, register.StatusCode);
        var user = (await register.Content.ReadFromJsonAsync<EntityId>())!;
        using var login = await client.PostAsJsonAsync("/api/auth/login", new { email, password });
        login.EnsureSuccessStatusCode();
        var token = (await login.Content.ReadFromJsonAsync<AccessToken>())!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessTokenValue);
        return user.Id;
    }

    public static async Task<Guid> CreateAsync(HttpClient client, string path, object data)
    {
        using var response = await client.PostAsJsonAsync(path, data);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<EntityId>())!.Id;
    }

    private static string FindApiRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "ProjectManagementAI.slnx")))
            directory = directory.Parent;
        return Path.Combine(directory!.FullName, "src", "Host", "ProjectManagementAI.Api");
    }

    private static string? CreateTestConnectionString()
    {
        var configured = Environment.GetEnvironmentVariable("WORKFLOW_TEST_POSTGRES");
        if (Environment.GetEnvironmentVariable("WORKFLOW_REQUIRE_POSTGRES") == "true" && string.IsNullOrWhiteSpace(configured))
            throw new InvalidOperationException("PostgreSQL acceptance requires WORKFLOW_TEST_POSTGRES; SQLite fallback is disabled.");
        return string.IsNullOrWhiteSpace(configured) ? null : new NpgsqlConnectionStringBuilder(configured)
        {
            Database = "workflow_test_" + Guid.NewGuid().ToString("N"),
            Pooling = false
        }.ConnectionString;
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        foreach (var connection in _connections)
            await connection.DisposeAsync();

        if (_postgres is not null)
        {
            var options = new DbContextOptionsBuilder<TaskManagementDbContext>().UseNpgsql(_postgres).Options;
            await using var db = new TaskManagementDbContext(options);
            await db.Database.EnsureDeletedAsync();
        }
    }

    private sealed class RiskContextFactory(DbContextOptions<RiskAiDbContext> options) : IDbContextFactory<RiskAiDbContext>
    {
        public RiskAiDbContext CreateDbContext() => new(options);
    }

    private sealed record EntityId(Guid Id);
    private sealed record AccessToken([property: System.Text.Json.Serialization.JsonPropertyName("accessToken")] string AccessTokenValue);
}
