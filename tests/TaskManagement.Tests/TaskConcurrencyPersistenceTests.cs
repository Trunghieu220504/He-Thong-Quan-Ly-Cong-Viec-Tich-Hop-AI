using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TaskManagement.Application.Abstractions;
using TaskManagement.Domain.Entities;
using TaskManagement.Domain.Enums;
using TaskManagement.Infrastructure.Persistence;

namespace TaskManagement.Tests;

/// <summary>
/// Concurrency token thật trên DB: hai DbContext cùng đọc một phiên bản thì lần lưu thứ hai phải bị từ chối.
/// Dùng SQLite trong bộ nhớ với cùng model như Postgres; kiểm tra trên PostgreSQL thật nằm ở phần chạy host.
/// </summary>
public sealed class TaskConcurrencyPersistenceTests : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private Guid _taskId;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        await using var db = NewContext();
        await db.Database.EnsureCreatedAsync();
        var task = ProjectTask.Create(Guid.NewGuid(), "Task", null, TaskPriority.Medium, null, null, Guid.NewGuid()).Value!;
        db.Tasks.Add(task);
        await db.SaveChangesAsync();
        _taskId = task.Id;
    }

    public async Task DisposeAsync() => await _connection.DisposeAsync();

    private TaskManagementDbContext NewContext() =>
        new(new DbContextOptionsBuilder<TaskManagementDbContext>().UseSqlite(_connection).Options);

    [Fact]
    public async Task New_task_is_stored_with_initial_version()
    {
        await using var db = NewContext();
        var stored = await db.Tasks.AsNoTracking().SingleAsync(t => t.Id == _taskId);
        Assert.Equal(ProjectTask.InitialVersion, stored.Version);
    }

    [Fact]
    public async Task Two_contexts_editing_the_same_version_second_save_is_rejected_and_first_change_survives()
    {
        await using var first = NewContext();
        await using var second = NewContext();
        var a = await first.Tasks.SingleAsync(t => t.Id == _taskId);
        var b = await second.Tasks.SingleAsync(t => t.Id == _taskId);

        a.ChangeStatus(ProjectTaskStatus.InProgress);
        await first.SaveChangesAsync();

        b.Assign(Guid.NewGuid());
        await Assert.ThrowsAsync<TaskConcurrencyException>(() => second.SaveChangesAsync());

        await using var verify = NewContext();
        var stored = await verify.Tasks.AsNoTracking().SingleAsync(t => t.Id == _taskId);
        Assert.Equal(ProjectTaskStatus.InProgress, stored.Status);
        Assert.Null(stored.AssigneeId);
        Assert.Equal(ProjectTask.InitialVersion + 1, stored.Version);
    }

    [Fact]
    public async Task Sequential_edits_each_bump_the_stored_version()
    {
        for (var i = 1; i <= 3; i++)
        {
            await using var db = NewContext();
            var task = await db.Tasks.SingleAsync(t => t.Id == _taskId);
            task.Update($"Tiêu đề {i}", null, TaskPriority.High, null, null, 0);
            await db.SaveChangesAsync();
        }

        await using var verify = NewContext();
        Assert.Equal(ProjectTask.InitialVersion + 3,
            (await verify.Tasks.AsNoTracking().SingleAsync(t => t.Id == _taskId)).Version);
    }
}
