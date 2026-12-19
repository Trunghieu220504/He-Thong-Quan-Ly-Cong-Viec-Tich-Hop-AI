using Identity.Contracts;
using TaskManagement.Application.Tasks.GetProjectTasks;
using TaskManagement.Domain.Entities;
using TaskManagement.Domain.Enums;

namespace TaskManagement.Application.Tests;

public sealed class GetProjectTaskAssigneeLookupTests
{
    [Fact]
    public async Task ResolvesDistinctAssigneesInOneCallAndKeepsMissingNamesNull()
    {
        var project = Guid.NewGuid();
        var viewer = Guid.NewGuid();
        var known = Guid.NewGuid();
        var absent = Guid.NewGuid();
        var projects = new FakeProjectsApi();
        projects.Roles[(project, viewer)] = "Viewer";
        var repository = new FakeTaskRepository();
        var assignees = new Guid?[] { known, known, absent, null };
        foreach (var assignee in assignees)
            repository.Add(ProjectTask.Create(project, "Task", null, TaskPriority.Low, assignee, null, viewer).Value!);
        var identity = new RecordingIdentity(known);
        var handler = new GetProjectTasksQueryHandler(new GetProjectTasksQueryValidator(), projects, identity, repository);

        var result = await handler.Handle(new GetProjectTasksQuery(project, viewer), CancellationToken.None);

        var batch = Assert.Single(identity.Batches);
        Assert.Equal(new[] { known, absent }, batch);
        Assert.Equal(new string?[] { "Người được giao", "Người được giao", null, null },
            result.Value!.Items.Select(task => task.AssigneeName));
    }

    private sealed class RecordingIdentity(Guid known) : IIdentityModuleApi
    {
        public List<Guid[]> Batches { get; } = [];

        public Task<bool> UserExistsAsync(Guid userId, CancellationToken cancellationToken = default) =>
            Task.FromResult(userId == known);

        public Task<UserSummary?> GetUserSummaryAsync(Guid userId, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Paged task lists must use the batch identity lookup.");

        public Task<IReadOnlyDictionary<Guid, UserSummary>> GetUserSummariesAsync(IReadOnlyCollection<Guid> ids,
            CancellationToken cancellationToken = default)
        {
            Batches.Add(ids.ToArray());
            return Task.FromResult<IReadOnlyDictionary<Guid, UserSummary>>(new Dictionary<Guid, UserSummary>
            {
                [known] = new(known, "known@example.test", "Người được giao"),
            });
        }
    }
}
