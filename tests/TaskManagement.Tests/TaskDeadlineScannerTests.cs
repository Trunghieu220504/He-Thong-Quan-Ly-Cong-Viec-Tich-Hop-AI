using System.Text.Json;
using Infrastructure.Persistence.Outbox;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaskManagement.Contracts.Events;
using TaskManagement.Domain.Entities;
using TaskManagement.Domain.Enums;
using TaskManagement.Infrastructure;
using TaskManagement.Infrastructure.Persistence;
using TaskManagement.Infrastructure.Reminders;

namespace TaskManagement.Tests;

public sealed class TaskDeadlineScannerTests
{
    [Fact]
    public async Task Queues_only_upcoming_tasks_and_allows_one_reminder_per_utc_day()
    {
        var now = new DateTimeOffset(2026, 12, 3, 23, 30, 0, TimeSpan.Zero);
        var clock = new TestClock(now);
        var projectId = Guid.NewGuid();
        var assigneeId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        ProjectTask Create(DateTimeOffset? due) => ProjectTask.Create(
            projectId, "Deadline", null, TaskPriority.Medium, assigneeId, due?.UtcDateTime, actorId).Value!;

        var dueNow = Create(now);
        var dueTomorrow = Create(now.AddHours(24));
        var unassigned = Create(now.AddHours(8));
        Assert.True(unassigned.Assign(null).IsSuccess);
        var alreadyDone = Create(now.AddHours(1));
        Assert.True(alreadyDone.ChangeStatus(ProjectTaskStatus.Done).IsSuccess);
        var deleted = Create(now.AddHours(1));
        Assert.True(deleted.Delete(actorId).IsSuccess);

        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var dbOptions = new DbContextOptionsBuilder<TaskManagementDbContext>().UseSqlite(connection).Options;
        await using var db = new TaskManagementDbContext(dbOptions);
        await db.Database.EnsureCreatedAsync();
        db.Tasks.AddRange(dueNow, dueTomorrow, unassigned, alreadyDone, deleted, Create(now.AddSeconds(-1)),
            Create(now.AddHours(25).AddSeconds(1)), Create(null));
        await db.SaveChangesAsync();

        var config = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["ConnectionStrings:Default"] = "Host=unused" }).Build();
        var services = new ServiceCollection().AddTaskManagementInfrastructure(config);
        services.AddScoped(_ => new TaskManagementDbContext(dbOptions));
        await using var provider = services.BuildServiceProvider();
        var scanner = new TaskDeadlineScanner(provider.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new TaskDeadlineScanOptions()), NullLogger<TaskDeadlineScanner>.Instance, clock);

        Assert.Equal(2, await scanner.ScanAsync());
        Assert.Equal(0, await scanner.ScanAsync());
        Assert.True(unassigned.Assign(assigneeId).IsSuccess);
        await db.SaveChangesAsync();
        Assert.Equal(1, await scanner.ScanAsync());
        clock.Now = now.AddHours(1);
        Assert.Equal(2, await scanner.ScanAsync());
        Assert.Equal(0, await scanner.ScanAsync());

        var messages = await db.OutboxMessages.AsNoTracking().ToListAsync();
        var reminders = messages.Select(m =>
            JsonSerializer.Deserialize<TaskDueSoonIntegrationEvent>(m.Payload, OutboxMessage.JsonOptions)!).ToList();
        Assert.Equal(5, reminders.Count);
        Assert.Equal(5, reminders.Select(r => r.EventId).Distinct().Count());
        Assert.Single(reminders, r => r.TaskId == dueNow.Id);
        Assert.Equal(2, reminders.Count(r => r.TaskId == dueTomorrow.Id));
        Assert.Equal(2, reminders.Count(r => r.TaskId == unassigned.Id));
        Assert.All(reminders, r =>
        {
            Assert.Equal(projectId, r.ProjectId);
            Assert.Equal(assigneeId, r.AssigneeId);
            Assert.Equal(DateTimeKind.Utc, r.DueDateUtc.Kind);
        });
    }

    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
