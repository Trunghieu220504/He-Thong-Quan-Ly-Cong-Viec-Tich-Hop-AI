using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TaskManagement.Application.Abstractions;
using TaskManagement.Contracts;
using TaskManagement.Domain.Entities;
using TaskManagement.Domain.Enums;
using TaskManagement.Infrastructure;
using TaskManagement.Infrastructure.Persistence;
using DomainStatus = TaskManagement.Domain.Enums.ProjectTaskStatus;

namespace TaskManagement.Tests;

/// <summary>Xóa mềm: hành vi của domain và việc mọi đường đọc (repository, ITaskModuleApi) bỏ qua task đã xóa.</summary>
public sealed class TaskSoftDeleteTests
{
    private static readonly DateTime Now = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    private static ProjectTask NewTask(Guid? projectId = null, string title = "Task", DomainStatus? status = null)
    {
        var task = ProjectTask.Create(projectId ?? Guid.NewGuid(), title, null, TaskPriority.Medium, null,
            Now.AddDays(-1), Guid.NewGuid()).Value!;
        if (status is { } s) task.ChangeStatus(s);
        return task;
    }

    // ---------- Domain ----------

    [Fact]
    public void New_task_is_not_deleted()
    {
        var task = NewTask();

        Assert.False(task.IsDeleted);
        Assert.Null(task.DeletedAt);
        Assert.Null(task.DeletedBy);
    }

    [Fact]
    public void Delete_marks_the_task_with_who_and_when()
    {
        var task = NewTask();
        var actor = Guid.NewGuid();

        var result = task.Delete(actor);

        Assert.True(result.IsSuccess);
        Assert.True(task.IsDeleted);
        Assert.Equal(actor, task.DeletedBy);
        Assert.Equal(DateTimeKind.Utc, task.DeletedAt!.Value.Kind);
        Assert.Equal(task.DeletedAt, task.UpdatedAt);
    }

    [Fact]
    public void Delete_bumps_the_version_once_and_repeating_it_does_not()
    {
        var task = NewTask();
        var before = task.Version;

        task.Delete(Guid.NewGuid());
        Assert.Equal(before + 1, task.Version);

        task.Delete(Guid.NewGuid());
        Assert.Equal(before + 1, task.Version);
    }

    [Fact]
    public void Delete_again_keeps_the_first_actor_and_time()
    {
        var task = NewTask();
        var first = Guid.NewGuid();
        task.Delete(first);
        var deletedAt = task.DeletedAt;

        var result = task.Delete(Guid.NewGuid());

        Assert.True(result.IsSuccess);
        Assert.Equal(first, task.DeletedBy);
        Assert.Equal(deletedAt, task.DeletedAt);
    }

    [Fact]
    public void Delete_rejects_an_empty_actor()
    {
        var task = NewTask();

        Assert.True(task.Delete(Guid.Empty).IsFailure);
        Assert.False(task.IsDeleted);
    }

    // ---------- Persistence (SQLite, cùng model với Postgres) ----------

    [Fact]
    public async Task Deleted_task_stays_in_the_table_but_is_hidden_from_normal_queries()
    {
        await using var f = await Fixture.CreateAsync();
        var kept = NewTask(title: "Giữ lại");
        var removed = NewTask(title: "Đã xóa");
        removed.Delete(Guid.NewGuid());
        await f.SeedAsync(kept, removed);

        Assert.Equal([kept.Id], await f.Db.Tasks.Select(t => t.Id).ToListAsync());
        Assert.Null(await f.Repository.GetByIdAsync(removed.Id));

        var preserved = await f.Db.Tasks.IgnoreQueryFilters().SingleAsync(t => t.Id == removed.Id);
        Assert.True(preserved.IsDeleted);
        Assert.NotNull(preserved.DeletedBy);
        Assert.Equal("Đã xóa", preserved.Title);
    }

    [Fact]
    public async Task Deleting_a_loaded_task_persists_the_flag()
    {
        await using var f = await Fixture.CreateAsync();
        var task = NewTask();
        await f.SeedAsync(task);
        var actor = Guid.NewGuid();

        var loaded = await f.Repository.GetByIdAsync(task.Id);
        loaded!.Delete(actor);
        await f.Db.SaveChangesAsync();
        f.Db.ChangeTracker.Clear();

        Assert.Null(await f.Repository.GetByIdAsync(task.Id));
        var row = await f.Db.Tasks.IgnoreQueryFilters().SingleAsync();
        Assert.True(row.IsDeleted);
        Assert.Equal(actor, row.DeletedBy);
    }

    [Fact]
    public async Task Project_task_list_excludes_deleted_tasks_in_items_and_total()
    {
        await using var f = await Fixture.CreateAsync();
        var projectId = Guid.NewGuid();
        var removed = NewTask(projectId);
        removed.Delete(Guid.NewGuid());
        await f.SeedAsync(NewTask(projectId), NewTask(projectId), removed);

        var (items, total) = await f.Repository.GetPageByProjectAsync(projectId, null, null, null, null, null, null, null, 1, 50);

        Assert.Equal(2, total);
        Assert.DoesNotContain(items, t => t.Id == removed.Id);
    }

    [Fact]
    public async Task Module_api_ignores_deleted_tasks_in_every_read()
    {
        await using var f = await Fixture.CreateAsync();
        var projectId = Guid.NewGuid();
        var todo = NewTask(projectId);
        var done = NewTask(projectId, status: DomainStatus.Done);
        var removedOverdue = NewTask(projectId);               // quá hạn nhưng đã xóa
        var removedDone = NewTask(projectId, status: DomainStatus.Done);
        removedOverdue.Delete(Guid.NewGuid());
        removedDone.Delete(Guid.NewGuid());
        await f.SeedAsync(todo, done, removedOverdue, removedDone);

        Assert.Null(await f.Api.GetTaskAsync(removedOverdue.Id));
        Assert.NotNull(await f.Api.GetTaskAsync(todo.Id));

        var counts = await f.Api.GetProjectStatsAsync(projectId, Now);
        Assert.Equal((2, 1, 0, 1, 1), (counts.Total, counts.Todo, counts.InProgress, counts.Done, counts.Overdue));

        var byStatus = await f.Api.CountByStatusAsync([todo.Id, done.Id, removedOverdue.Id, removedDone.Id]);
        Assert.Equal((2, 1, 0, 1), (byStatus.Total, byStatus.Todo, byStatus.InProgress, byStatus.Done));

        var listed = await f.Api.GetProjectTasksAsync(projectId);
        Assert.Equal(new[] { todo.Id, done.Id }.Order(), listed.Select(t => t.Id).Order());
    }

    [Fact]
    public async Task Task_planning_survives_reload_and_omitted_checklist_is_preserved()
    {
        await using var fixture = await Fixture.CreateAsync();
        var projectId = Guid.NewGuid();
        var task = ProjectTask.Create(projectId, "Review", null, TaskPriority.Low, null, null, Guid.NewGuid(),
            2.5, 30, ["QA"], [new(" Review UI ", true)]).Value!;
        await fixture.SeedAsync(task);
        var (items, total) = await fixture.Repository.GetPageByProjectAsync(projectId, null, null, null,
            "REVI", null, null, "qa", 1, 1);
        Assert.Equal(1, total);
        var loaded = Assert.Single(items);
        Assert.Equal(new TaskChecklistItem("Review UI", true), Assert.Single(loaded.Subtasks));
        Assert.Equal(2.5, loaded.EstimatedHours);
        Assert.Equal(30, loaded.ProgressPercent);
        Assert.True(loaded.Update("Review", null, TaskPriority.Low, null, 0, 0).IsSuccess);
        Assert.Single(loaded.Subtasks);
        Assert.True(loaded.Update("Review", null, TaskPriority.Low, null, 0, 0, [], []).IsSuccess);
        Assert.Empty(loaded.Subtasks);
        Assert.Empty(loaded.Labels);
    }

    [Fact]
    public void Postgres_migration_matches_the_task_model()
    {
        using var db = new TaskManagementDbContext(new DbContextOptionsBuilder<TaskManagementDbContext>()
            .UseNpgsql("Host=unused").Options);
        Assert.Contains("20261220120000_AddTaskChecklist", db.Database.GetMigrations());
        Assert.False(db.Database.HasPendingModelChanges());
    }

    private sealed class Fixture(TaskManagementDbContext db, ServiceProvider provider, SqliteConnection connection)
        : IAsyncDisposable
    {
        public TaskManagementDbContext Db { get; } = db;
        public ITaskModuleApi Api { get; } = provider.GetRequiredService<ITaskModuleApi>();
        public ITaskRepository Repository { get; } = provider.GetRequiredService<ITaskRepository>();

        public static async Task<Fixture> CreateAsync()
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var db = new TaskManagementDbContext(
                new DbContextOptionsBuilder<TaskManagementDbContext>().UseSqlite(connection).Options);
            await db.Database.EnsureCreatedAsync();

            var configuration = new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { ["ConnectionStrings:Default"] = "Host=unused" }).Build();
            var services = new ServiceCollection();
            services.AddTaskManagementInfrastructure(configuration);
            services.AddScoped(_ => db);
            return new Fixture(db, services.BuildServiceProvider(), connection);
        }

        public async Task SeedAsync(params ProjectTask[] tasks)
        {
            Db.Tasks.AddRange(tasks);
            await Db.SaveChangesAsync();
            Db.ChangeTracker.Clear();
        }

        public async ValueTask DisposeAsync()
        {
            await provider.DisposeAsync();
            await Db.DisposeAsync();
            await connection.DisposeAsync();
        }
    }
}
