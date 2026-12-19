using SharedKernel;
using TaskManagement.Application.Tasks;
using TaskManagement.Application.Abstractions;
using TaskManagement.Domain.Enums;

namespace TaskManagement.Application.Tests;

/// <summary>Handler sửa công việc trả Conflict (409) khi phiên bản client đọc đã cũ hoặc khi lưu bị tranh chấp.</summary>
public sealed class TaskConcurrencyHandlerTests
{
    private const string Assign = "assign";
    private const string Status = "status";
    private const string Update = "update";

    private static Task<Result<TaskDto>> Run(TaskEventFixture f, string operation, int? version) => operation switch
    {
        Assign => f.AssignAsync(null, expectedVersion: version),
        Status => f.StatusAsync("InProgress", expectedVersion: version),
        Update => f.UpdateAsync("Tiêu đề mới", version),
        _ => throw new ArgumentOutOfRangeException(nameof(operation))
    };

    [Theory]
    [InlineData(Assign)]
    [InlineData(Status)]
    [InlineData(Update)]
    public async Task Stale_version_returns_conflict_without_saving_or_publishing(string operation)
    {
        using var f = new TaskEventFixture();
        f.Task.ChangeStatus(ProjectTaskStatus.InProgress); // phiên bản hiện tại là 2, client còn giữ bản 1
        var current = f.Task.Version;
        var title = f.Task.Title;

        var result = await Run(f, operation, current - 1);

        Assert.Equal(ErrorType.Conflict, result.ErrorType);
        Assert.Equal(0, f.UnitOfWork.SuccessfulSaves);
        Assert.Empty(f.Bus.Enqueued);
        Assert.Empty(f.Bus.Events);
        Assert.Equal(current, f.Task.Version);
        Assert.Equal(title, f.Task.Title);
    }

    [Theory]
    [InlineData(Assign)]
    [InlineData(Status)]
    [InlineData(Update)]
    public async Task Matching_version_succeeds_and_returns_the_next_version(string operation)
    {
        using var f = new TaskEventFixture();
        var before = f.Task.Version;

        var result = await Run(f, operation, before);

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(before + 1, result.Value!.Version);
        Assert.Equal(1, f.UnitOfWork.SuccessfulSaves);
    }

    [Theory]
    [InlineData(Assign, null)]
    [InlineData(Status, null)]
    [InlineData(Update, null)]
    [InlineData(Assign, 0)]
    [InlineData(Status, 0)]
    [InlineData(Update, 0)]
    [InlineData(Assign, -1)]
    [InlineData(Status, -1)]
    [InlineData(Update, -1)]
    public async Task Missing_or_nonpositive_version_rejects_without_changing_task_or_outbox(string operation, int? version)
    {
        using var f = new TaskEventFixture();
        var before = f.Task.Version;
        var result = await Run(f, operation, version);

        Assert.Equal(ErrorType.Validation, result.ErrorType);
        Assert.Equal(before, f.Task.Version);
        Assert.Equal(0, f.UnitOfWork.SuccessfulSaves);
        Assert.Empty(f.Bus.Enqueued);
        Assert.Empty(f.Bus.Events);
    }

    [Theory]
    [InlineData(Assign)]
    [InlineData(Status)]
    [InlineData(Update)]
    public async Task Concurrent_save_conflict_returns_conflict_and_publishes_nothing(string operation)
    {
        using var f = new TaskEventFixture();
        f.UnitOfWork.Failure = new TaskConcurrencyException();

        var result = await Run(f, operation, f.Task.Version);

        Assert.Equal(ErrorType.Conflict, result.ErrorType);
        Assert.Empty(f.Bus.Events);
        Assert.DoesNotContain("publish", f.UnitOfWork.Operations);
    }

    [Fact]
    public async Task Permission_is_checked_before_version_so_a_viewer_gets_forbidden_not_conflict()
    {
        using var f = new TaskEventFixture();
        f.Projects.Roles[(f.ProjectId, f.ActorId)] = "Viewer";

        var result = await f.StatusAsync("InProgress", expectedVersion: f.Task.Version - 1);

        Assert.Equal(ErrorType.Forbidden, result.ErrorType);
    }

    [Theory]
    [InlineData(Assign)]
    [InlineData(Status)]
    [InlineData(Update)]
    public async Task Viewer_without_version_is_forbidden_before_version_validation(string operation)
    {
        using var f = new TaskEventFixture();
        f.Projects.Roles[(f.ProjectId, f.ActorId)] = "Viewer";

        var result = await Run(f, operation, null);

        Assert.Equal(ErrorType.Forbidden, result.ErrorType);
        Assert.Equal(0, f.UnitOfWork.SuccessfulSaves);
        Assert.Empty(f.Bus.Enqueued);
    }
}
