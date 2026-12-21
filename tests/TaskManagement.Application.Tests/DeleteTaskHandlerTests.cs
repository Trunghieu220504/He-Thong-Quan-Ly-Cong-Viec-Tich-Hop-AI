using SharedKernel;
using TaskManagement.Contracts.Events;

namespace TaskManagement.Application.Tests;

/// <summary>Xóa task: chỉ Owner/Admin, task không tồn tại hoặc đã xóa trả 404, xóa mềm giữ dòng dữ liệu.</summary>
public sealed class DeleteTaskHandlerTests
{
    [Theory]
    [InlineData("Owner")]
    [InlineData("Admin")]
    public async Task Owner_and_admin_can_delete_and_the_task_is_soft_deleted(string role)
    {
        using var f = new TaskEventFixture();
        f.Projects.Roles[(f.ProjectId, f.ActorId)] = role;

        var result = await f.DeleteAsync();

        Assert.True(result.IsSuccess, result.Error);
        Assert.True(f.Task.IsDeleted);
        Assert.Equal(f.ActorId, f.Task.DeletedBy);
        Assert.NotNull(f.Task.DeletedAt);
        Assert.Equal(1, f.UnitOfWork.SuccessfulSaves);
    }

    [Theory]
    [InlineData("Member")]
    [InlineData("Viewer")]
    public async Task Member_and_viewer_are_forbidden_and_nothing_changes(string role)
    {
        using var f = new TaskEventFixture();
        f.Projects.Roles[(f.ProjectId, f.ActorId)] = role;

        var result = await f.DeleteAsync();

        Assert.Equal(ErrorType.Forbidden, result.ErrorType);
        Assert.False(f.Task.IsDeleted);
        Assert.Equal(0, f.UnitOfWork.SuccessfulSaves);
    }

    [Fact]
    public async Task Non_member_is_forbidden()
    {
        using var f = new TaskEventFixture();
        f.Projects.Roles.Remove((f.ProjectId, f.ActorId));

        var result = await f.DeleteAsync();

        Assert.Equal(ErrorType.Forbidden, result.ErrorType);
        Assert.False(f.Task.IsDeleted);
        Assert.Equal(0, f.UnitOfWork.SuccessfulSaves);
    }

    [Fact]
    public async Task Unknown_task_returns_not_found()
    {
        using var f = new TaskEventFixture();

        var result = await f.DeleteAsync(Guid.NewGuid());

        Assert.Equal(ErrorType.NotFound, result.ErrorType);
        Assert.Equal(0, f.UnitOfWork.SuccessfulSaves);
    }

    [Fact]
    public async Task Deleting_twice_returns_not_found_the_second_time()
    {
        using var f = new TaskEventFixture();
        Assert.True((await f.DeleteAsync()).IsSuccess);

        var again = await f.DeleteAsync();

        Assert.Equal(ErrorType.NotFound, again.ErrorType);
        Assert.Equal(1, f.UnitOfWork.SuccessfulSaves);
        Assert.Single(f.Bus.Events);
    }

    [Fact]
    public async Task Deleted_task_can_no_longer_be_edited()
    {
        using var f = new TaskEventFixture();
        Assert.True((await f.DeleteAsync()).IsSuccess);

        var status = await f.StatusAsync("InProgress");

        Assert.Equal(ErrorType.NotFound, status.ErrorType);
    }

    [Fact]
    public async Task Deleting_persists_a_scope_change_event_before_dispatch()
    {
        using var f = new TaskEventFixture();

        Assert.True((await f.DeleteAsync()).IsSuccess);

        var deleted = Assert.IsType<TaskDeletedIntegrationEvent>(Assert.Single(f.Bus.Events));
        Assert.Equal(f.Task.Id, deleted.TaskId);
        Assert.Equal(f.ProjectId, deleted.ProjectId);
        Assert.Equal(f.Task.DeletedAt, deleted.OccurredAtUtc);
        Assert.Equal(new[] { "enqueue", "save", "publish" }, f.UnitOfWork.Operations);
    }
}
