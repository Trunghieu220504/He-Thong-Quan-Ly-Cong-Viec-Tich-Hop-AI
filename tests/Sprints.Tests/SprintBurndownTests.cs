using Projects.Contracts;
using Sprints.Application.Abstractions;
using Sprints.Application.Sprints.GetSprintBurndown;
using Sprints.Domain.Entities;
using TaskManagement.Contracts;

namespace Sprints.Tests;

/// <summary>Burndown chỉ tính task còn tồn tại: task đã xóa mềm bị bỏ khỏi cả tổng lẫn phần đã xong.</summary>
public sealed class SprintBurndownTests
{
    [Fact]
    public async Task Total_counts_only_tasks_that_still_exist()
    {
        var projectId = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var sprint = Sprint.Create(projectId, "Sprint 1", null, null, null).Value!;
        // 3 task trong sprint nhưng chỉ 2 còn tồn tại (1 đã xóa mềm), trong đó 1 đã Done.
        foreach (var _ in Enumerable.Range(0, 3))
            Assert.True(sprint.AddTask(Guid.NewGuid()).IsSuccess);

        var handler = new GetSprintBurndownQueryHandler(
            new Projects(actor), new TaskApi(new TaskStatusCounts(2, 1, 0, 1)), new SprintRepo(sprint));

        var result = await handler.Handle(new GetSprintBurndownQuery(sprint.Id, actor), CancellationToken.None);

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(2, result.Value!.TotalTasks);
        Assert.Equal(1, result.Value.CompletedTasks);
        Assert.Equal(1, result.Value.RemainingTasks);
    }

    private sealed class Projects(Guid member) : IProjectsModuleApi
    {
        public Task<string?> GetMemberRoleAsync(Guid projectId, Guid userId, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(userId == member ? "Member" : null);
        public Task<bool> ProjectExistsAsync(Guid projectId, CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    private sealed class SprintRepo(Sprint sprint) : ISprintRepository
    {
        public Task<Sprint?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult<Sprint?>(id == sprint.Id ? sprint : null);
        public Task<IReadOnlyList<Sprint>> GetByProjectIdAsync(Guid projectId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<bool> HasActiveSprintAsync(Guid projectId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public void Add(Sprint value) => throw new NotSupportedException();
        public void Remove(Sprint value) => throw new NotSupportedException();
    }

    private sealed class TaskApi(TaskStatusCounts counts) : ITaskModuleApi
    {
        public Task<int> QueueDueSoonRemindersAsync(DateTime utcNow, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<TaskStatusCounts> CountByStatusAsync(IReadOnlyCollection<Guid> taskIds, CancellationToken cancellationToken = default) =>
            Task.FromResult(counts);
        public Task<ProjectTaskStats> GetProjectStatsAsync(Guid projectId, DateTime utcNow, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<TaskSummary>> GetProjectTasksAsync(Guid projectId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<TaskSummary?> GetTaskAsync(Guid taskId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
