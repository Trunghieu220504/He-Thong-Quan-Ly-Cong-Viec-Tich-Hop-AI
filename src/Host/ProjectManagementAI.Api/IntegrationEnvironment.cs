using Identity.Application.Abstractions;
using Identity.Domain;
using Identity.Domain.ValueObjects;
using Identity.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Projects.Domain.Entities;
using Projects.Domain.Enums;
using Projects.Infrastructure.Persistence;

namespace ProjectManagementAI.Api;

public static class IntegrationEnvironment
{
    public static void ValidateIntegrationEnvironment(this WebApplicationBuilder builder)
    {
        if (!builder.Configuration.GetValue<bool>("Integration:Enabled")) return;
        if (!builder.Environment.IsEnvironment("Integration"))
            throw new InvalidOperationException("Integration fixtures require ASPNETCORE_ENVIRONMENT=Integration.");
        if (!builder.Configuration.GetValue<bool>(DatabaseMigrationExtensions.ConfigKey))
            throw new InvalidOperationException("Integration fixtures require Database__MigrateOnStartup=true.");
        var password = builder.Configuration["Integration:SeedPassword"];
        if (string.IsNullOrWhiteSpace(password) || password.Length < 12 || System.Text.Encoding.UTF8.GetByteCount(password) > 72)
            throw new InvalidOperationException("Integration__SeedPassword requires at least 12 characters and at most 72 UTF-8 bytes.");
        foreach (var key in new[] { "Storage:Endpoint", "Storage:Bucket", "Storage:AccessKey", "Storage:SecretKey", "Smtp:Host", "AiService:BaseUrl" })
            if (string.IsNullOrWhiteSpace(builder.Configuration[key]))
                throw new InvalidOperationException($"Integration configuration requires {key}.");
        if (builder.Configuration.GetValue<int>("Smtp:Port") is < 1 or > 65535)
            throw new InvalidOperationException("Smtp__Port must be between 1 and 65535.");
        foreach (var key in new[] { "Storage:Endpoint", "AiService:BaseUrl" })
            if (!Uri.TryCreate(builder.Configuration[key], UriKind.Absolute, out var uri) ||
                (uri.Scheme != "http" && uri.Scheme != "https"))
                throw new InvalidOperationException($"{key} must be an absolute HTTP(S) URL.");
    }

    public static async Task SeedIntegrationEnvironmentAsync(this WebApplication app)
    {
        if (!app.Configuration.GetValue<bool>("Integration:Enabled")) return;
        using var scope = app.Services.CreateScope();
        var identity = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var projects = scope.ServiceProvider.GetRequiredService<ProjectsDbContext>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        var users = new List<User>();
        // Reserved test addresses and domain factories keep fixtures aligned with business rules.
        foreach (var role in new[] { UserRole.Admin, UserRole.Pm, UserRole.Member })
        {
            var email = Email.Create($"integration-{role.ToString().ToLowerInvariant()}@example.test");
            var user = await identity.Users.SingleOrDefaultAsync(u => u.Email == email);
            if (user is null)
            {
                user = User.Create(email, PasswordHash.Create(hasher.Hash(app.Configuration["Integration:SeedPassword"]!)),
                    $"Integration {role}", role);
                identity.Users.Add(user);
                await identity.SaveChangesAsync();
            }
            if (user.Role != role)
                throw new InvalidOperationException("Integration fixture user has an unexpected role.");
            users.Add(user);
        }
        var owner = users.Single(u => u.Role == UserRole.Pm);
        var project = await projects.Projects.Include(p => p.Members)
            .SingleOrDefaultAsync(p => p.Name == "PMS Integration Fixture" && p.OwnerId == owner.Id);
        if (project is null)
        {
            project = Project.Create("PMS Integration Fixture", "Synthetic integration data only", owner.Id).Value!;
            projects.Projects.Add(project);
        }
        foreach (var user in users.Where(u => u.Id != owner.Id))
            if (!project.Members.Any(m => m.UserId == user.Id))
            {
                var result = project.AddMember(user.Id, user.Role == UserRole.Admin ? ProjectRole.Admin : ProjectRole.Member);
                if (result.IsFailure) throw new InvalidOperationException("Integration project membership creation failed.");
            }
        await projects.SaveChangesAsync();
        app.Logger.LogInformation("Synthetic integration users, roles and project are ready.");
    }
}
