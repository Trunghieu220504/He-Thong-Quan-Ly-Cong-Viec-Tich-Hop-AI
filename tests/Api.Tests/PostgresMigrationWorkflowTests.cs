using Identity.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using TaskManagement.Infrastructure.Persistence;

namespace Api.Tests;

internal sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WORKFLOW_TEST_POSTGRES")))
            Skip = "Set WORKFLOW_TEST_POSTGRES to run this PostgreSQL integration test.";
    }
}

public sealed class PostgresMigrationWorkflowTests
{
    [PostgresFact]
    public async Task Upgrading_initial_identity_and_task_schemas_preserves_existing_records()
    {
        const string email = "legacy-user@example.test";
        const string title = "Legacy task";
        var user = Guid.NewGuid();
        var task = Guid.NewGuid();
        var project = Guid.NewGuid();
        var database = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("WORKFLOW_TEST_POSTGRES"))
        {
            Database = $"workflow_test_upgrade_{Guid.NewGuid():N}",
            Pooling = false
        }.ConnectionString;
        var identityOptions = new DbContextOptionsBuilder<IdentityDbContext>().UseNpgsql(database,
            options => options.MigrationsHistoryTable("__EFMigrationsHistory", IdentityDbContext.Schema)).Options;
        var taskOptions = new DbContextOptionsBuilder<TaskManagementDbContext>().UseNpgsql(database,
            options => options.MigrationsHistoryTable("__EFMigrationsHistory", TaskManagementDbContext.Schema)).Options;

        await using var identity = new IdentityDbContext(identityOptions);
        await using var tasks = new TaskManagementDbContext(taskOptions);
        try
        {
            await identity.GetService<IMigrator>().MigrateAsync("20261013170741_InitIdentity");
            await tasks.GetService<IMigrator>().MigrateAsync("20261025043733_InitTasks");
            await identity.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO identity.users ("Id", "Email", "PasswordHash", "DisplayName", "Role", "CreatedAt")
                VALUES ({user}, {email}, 'existing-test-hash', 'Legacy User', 'Member', NOW())
                """);
            await tasks.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO tasks.tasks ("Id", "ProjectId", "Title", "Status", "Priority", "CreatedBy", "CreatedAt")
                VALUES ({task}, {project}, {title}, 'Todo', 'Low', {user}, NOW())
                """);

            await identity.Database.MigrateAsync();
            await tasks.Database.MigrateAsync();
            Assert.Equal(email, (await identity.Users.SingleAsync(x => x.Id == user)).Email.Value);
            var upgradedTask = await tasks.Tasks.SingleAsync(x => x.Id == task);
            Assert.Equal(title, upgradedTask.Title);
            Assert.Equal(user, upgradedTask.CreatedBy);
            Assert.Equal(1, upgradedTask.Version);
            Assert.Empty(upgradedTask.Labels);
            Assert.Empty(upgradedTask.Subtasks);
            Assert.Empty(await identity.Database.GetPendingMigrationsAsync());
            Assert.Empty(await tasks.Database.GetPendingMigrationsAsync());
        }
        finally
        {
            await tasks.Database.EnsureDeletedAsync();
        }
    }
}
