using System.Text;
using Dashboard.Application;
using Dashboard.Api.Endpoints;
using System.Text.Json.Serialization;
using EventBus;
using Identity.Api.Endpoints;
using Identity.Application;
using Identity.Infrastructure;
using Identity.Infrastructure.Security;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.IdentityModel.Tokens;
using ProjectManagementAI.Api;
using ProjectManagementAI.Api.Health;
using Projects.Api.Endpoints;
using Projects.Application;
using Projects.Infrastructure;
using RiskAI.Api.Endpoints;
using RiskAI.Application;
using RiskAI.Infrastructure;
using Sprints.Api.Endpoints;
using Sprints.Application;
using Sprints.Infrastructure;
using TaskManagement.Api.Endpoints;
using TaskManagement.Application;
using TaskManagement.Infrastructure;
using Notifications.Api;
using Notifications.Application;
using Notifications.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

// ---- Application layer: MediatR + FluentValidation của từng module ----
builder.Services.AddMediatR(cfg => cfg.RegisterServicesFromAssemblies(
    typeof(Identity.Application.DependencyInjection).Assembly,
    typeof(Projects.Application.DependencyInjection).Assembly,
    typeof(Sprints.Application.DependencyInjection).Assembly,
    typeof(RiskAI.Application.DependencyInjection).Assembly,
    typeof(TaskManagement.Application.DependencyInjection).Assembly,
    typeof(Notifications.Application.DependencyInjection).Assembly,
    typeof(Dashboard.Application.DependencyInjection).Assembly));

builder.Services.AddIdentityApplication();
builder.Services.AddProjectsApplication();
builder.Services.AddSprintsApplication();
builder.Services.AddTaskManagementApplication();
builder.Services.AddRiskAIApplication();
builder.Services.AddNotificationsApplication();
builder.Services.AddNotificationsRealtime();
builder.Services.AddDashboardApplication();

// ---- Bus sự kiện tích hợp chạy trong tiến trình (handler lỗi chỉ ghi log, không làm hỏng bên phát) ----
builder.Services.AddInProcessEventBus();

// ---- Infrastructure: DbContext (schema "identity"), BCrypt, JWT generator ----
builder.Services.AddIdentityInfrastructure(builder.Configuration);

builder.Services.AddProjectsInfrastructure(builder.Configuration);
// Đăng ký ITaskModuleApi thật trước để các TryAdd dự phòng của Sprints/RiskAI bị bỏ qua (không để hai bản cùng tồn tại).
builder.Services.AddTaskManagementInfrastructure(builder.Configuration);
builder.Services.AddSprintsInfrastructure(builder.Configuration);

// ---- RiskAI: HttpClient gọi ai-service (AiService:BaseUrl, mặc định http://localhost:8000) ----
builder.Services.AddRiskAIInfrastructure(builder.Configuration);

builder.Services.AddNotificationsInfrastructure(builder.Configuration);

// ---- Authentication: JWT Bearer (khớp JwtTokenGenerator) ----
var jwt = builder.Configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>() ?? new JwtOptions();
if (jwt.SecretKey.Length < 32)
    throw new InvalidOperationException(
        "Thiếu Jwt:SecretKey (>= 32 ký tự). Dùng: dotnet user-secrets set \"Jwt:SecretKey\" \"<chuỗi ngẫu nhiên>\" hoặc biến môi trường Jwt__SecretKey.");

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.MapInboundClaims = false; // giữ nguyên tên claim: sub, email, name, role
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwt.Issuer,
            ValidateAudience = true,
            ValidAudience = jwt.Audience, // refresh token dùng audience khác nên bị từ chối ở đây
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.SecretKey)),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30),
            NameClaimType = "name",
            RoleClaimType = "role"
        };
        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                var accessToken = context.Request.Query["access_token"];
                var path = context.HttpContext.Request.Path;
                if (!string.IsNullOrEmpty(accessToken) && path.StartsWithSegments("/hubs"))
                {
                    context.Token = accessToken;
                }
                return Task.CompletedTask;
            }
        };
    });
builder.Services.AddAuthorization();

// ---- JSON: enum nhận/trả dạng chuỗi ("Todo", không phải 0) để khớp contract với web ----
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false)));

// ---- CORS: chỉ bật khi có Cors:AllowedOrigins (appsettings.Development.json khai báo origin của web dev) ----
var corsOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
if (corsOrigins.Length == 0 || corsOrigins.Any(string.IsNullOrWhiteSpace))
    throw new InvalidOperationException("Set Cors__AllowedOrigins__0 to an allowed browser origin.");

if (corsOrigins.Any(origin => !Uri.TryCreate(origin, UriKind.Absolute, out var uri)
                              || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                              || !string.IsNullOrEmpty(uri.AbsolutePath.Trim('/'))
                              || !string.IsNullOrEmpty(uri.Query)
                              || !string.IsNullOrEmpty(uri.Fragment)))
    throw new InvalidOperationException("Cors:AllowedOrigins entries must be absolute HTTP(S) origins without a path.");

builder.Services.AddCors(options => options.AddDefaultPolicy(policy =>
    policy.WithOrigins(corsOrigins).AllowAnyHeader().AllowAnyMethod()));

var httpsRedirectEnabled = builder.Configuration.GetValue<bool?>("Https:RedirectEnabled")
    ?? !builder.Environment.IsDevelopment();

// ---- Health: /health = tiến trình còn sống; /health/ready = đã nối được DB (tag "ready") ----
builder.Services.AddHealthChecks()
    .AddCheck<DatabaseReadinessHealthCheck>(DatabaseReadinessHealthCheck.Name, tags: [DatabaseReadinessHealthCheck.ReadyTag]);
builder.Services.AddOpenApi();

var app = builder.Build();

// Tự migrate nếu Database:MigrateOnStartup=true (mặc định tắt). Chạy trước khi nhận request.
await app.MigrateDatabasesAsync();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

if (httpsRedirectEnabled) app.UseHttpsRedirection();
app.UseCors();
app.UseAuthentication();
app.UseAuthorization();

// Liveness: không chạy check nào nên vẫn 200 khi DB chết (để container không bị khởi động lại oan).
app.MapHealthChecks("/health", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
// Readiness: 200 khi nối được DB, 503 khi không.
app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains(DatabaseReadinessHealthCheck.ReadyTag)
}).AllowAnonymous();
app.MapAuthEndpoints();
app.MapProjectsEndpoints();
app.MapSprintsEndpoints();
app.MapTaskManagementEndpoints();
app.MapRiskAIEndpoints();
app.MapNotificationsEndpoints();
app.MapDashboardEndpoints();

app.Run();

public partial class Program; // cho WebApplicationFactory trong integration tests
