using EventBus;
using Identity.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Projects.Contracts;
using SharedKernel;
using TaskManagement.Application;
using TaskManagement.Application.Abstractions;
using TaskManagement.Application.Tasks;
using TaskManagement.Application.Tasks.AssignTask;
using TaskManagement.Application.Tasks.ChangeTaskStatus;
using TaskManagement.Application.Tasks.CreateTask;
using TaskManagement.Application.Tasks.DeleteTask;
using TaskManagement.Application.Tasks.UpdateTask;
using TaskManagement.Domain.Entities;
using TaskManagement.Domain.Enums;

namespace TaskManagement.Application.Tests;

internal sealed class TaskEventFixture : IDisposable
{
    public Guid ProjectId { get; } = Guid.NewGuid();
    public Guid ActorId { get; } = Guid.NewGuid();
    public Guid CreatorId { get; } = Guid.NewGuid();
    public Guid MemberId { get; } = Guid.NewGuid();
    public ProjectTask Task { get; }
    public FakeTaskRepository Repository { get; } = new();
    public FakeTaskUnitOfWork UnitOfWork { get; } = new();
    public RecordingOutbox Bus { get; }
    public FakeProjectsApi Projects { get; } = new();
    private readonly ServiceProvider _services;

    public TaskEventFixture(bool assigned = true)
    {
        Task = ProjectTask.Create(ProjectId, "Event task", null, TaskPriority.Medium,
            assigned ? MemberId : null, null, CreatorId).Value!;
        Repository.Tasks.Add(Task);
        Projects.Roles[(ProjectId, ActorId)] = "Owner";
        Projects.Roles[(ProjectId, MemberId)] = "Member";
        Bus = new RecordingOutbox(UnitOfWork);
        var services = new ServiceCollection();
        services.AddTaskManagementApplication();
        services.AddSingleton<ITaskRepository>(Repository);
        services.AddSingleton<ITaskManagementUnitOfWork>(UnitOfWork);
        services.AddSingleton<IProjectsModuleApi>(Projects);
        services.AddSingleton<IIdentityModuleApi, FakeIdentityApi>();
        services.AddSingleton<IIntegrationEventOutbox>(Bus);
        _services = services.BuildServiceProvider();
    }

    public Task<Result<TaskDto>> RunAsync(string operation, CancellationToken ct = default) => operation switch
    {
        "assign" => AssignAsync(null, ct),
        "status" => StatusAsync("InProgress", ct),
        "create" => CreateAsync(MemberId, ct),
        _ => throw new ArgumentOutOfRangeException(nameof(operation))
    };

    public Task<Result<TaskDto>> AssignAsync(Guid? assignee, CancellationToken ct = default) =>
        AssignAsync(assignee, Task.Version, ct);

    public Task<Result<TaskDto>> AssignAsync(Guid? assignee, int? expectedVersion, CancellationToken ct = default) =>
        ActivatorUtilities.CreateInstance<AssignTaskCommandHandler>(_services)
            .Handle(new AssignTaskCommand(Task.Id, ActorId, assignee, expectedVersion), ct);

    public Task<Result<TaskDto>> StatusAsync(string status, CancellationToken ct = default) =>
        StatusAsync(status, Task.Version, ct);

    public Task<Result<TaskDto>> StatusAsync(string status, int? expectedVersion, CancellationToken ct = default) =>
        ActivatorUtilities.CreateInstance<ChangeTaskStatusCommandHandler>(_services)
            .Handle(new ChangeTaskStatusCommand(Task.Id, ActorId, status, expectedVersion), ct);

    public Task<Result<TaskDto>> UpdateAsync(string title, CancellationToken ct = default) =>
        UpdateAsync(title, Task.Version, ct);

    public Task<Result<TaskDto>> UpdateAsync(string title, int? expectedVersion, CancellationToken ct = default) =>
        ActivatorUtilities.CreateInstance<UpdateTaskCommandHandler>(_services)
            .Handle(new UpdateTaskCommand(Task.Id, ActorId, title, null, "High", null, null, 0, expectedVersion), ct);

    public Task<Result> DeleteAsync(Guid? taskId = null, CancellationToken ct = default) =>
        ActivatorUtilities.CreateInstance<DeleteTaskCommandHandler>(_services)
            .Handle(new DeleteTaskCommand(taskId ?? Task.Id, ActorId), ct);

    public Task<Result<TaskDto>> CreateAsync(Guid? assignee, CancellationToken ct = default) =>
        ActivatorUtilities.CreateInstance<CreateTaskCommandHandler>(_services)
            .Handle(new CreateTaskCommand(ProjectId, ActorId, "Created assigned task", null,
                "Medium", assignee, null), ct);

    public void Dispose() => _services.Dispose();
}

internal sealed class FakeTaskRepository : ITaskRepository
{
    public List<ProjectTask> Tasks { get; } = [];
    public Task<ProjectTask?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        Task.FromResult(Tasks.SingleOrDefault(t => t.Id == id && !t.IsDeleted)); // như query filter xóa mềm của EF
    public void Add(ProjectTask task) => Tasks.Add(task);
    public Task<bool> HasChildrenAsync(Guid id, bool openOnly, CancellationToken ct) =>
        Task.FromResult(Tasks.Any(t => !t.IsDeleted && t.ParentTaskId == id && (!openOnly || t.Status != ProjectTaskStatus.Done)));
    public Task<Guid[]> GetAssignedUserIdsAsync(Guid projectId, CancellationToken cancellationToken) =>
        Task.FromResult(Tasks.Where(t => t.ProjectId == projectId && !t.IsDeleted).Select(t => t.AssigneeId).OfType<Guid>().Distinct().ToArray());
    public Task<(IReadOnlyList<ProjectTask> Items, int TotalCount)> GetPageByProjectAsync(
        Guid projectId, ProjectTaskStatus? status, TaskPriority? priority, Guid? assigneeId,
        string? search, DateTime? dueFrom, DateTime? dueTo, string? label, int page, int pageSize,
        CancellationToken cancellationToken = default, Guid[]? searchAssignees = null)
    {
        var matching = Tasks.Where(task => task.ProjectId == projectId && !task.IsDeleted
            && (status is null || task.Status == status)
            && (priority is null || task.Priority == priority)
            && (assigneeId is null || task.AssigneeId == assigneeId)
            && (string.IsNullOrWhiteSpace(search) || task.Title.Contains(search, StringComparison.OrdinalIgnoreCase)
                || (task.AssigneeId.HasValue && searchAssignees?.Contains(task.AssigneeId.Value) == true)
                || task.Id.ToString().Contains(search, StringComparison.OrdinalIgnoreCase)
                || task.Description?.Contains(search, StringComparison.OrdinalIgnoreCase) == true)
            && (dueFrom is null || task.DueDate >= dueFrom)
            && (dueTo is null || task.DueDate <= dueTo)
            && (string.IsNullOrWhiteSpace(label) || task.Labels.Contains(label, StringComparer.OrdinalIgnoreCase))).ToArray();
        return Task.FromResult<(IReadOnlyList<ProjectTask>, int)>((matching.Skip((page - 1) * pageSize)
            .Take(pageSize).ToArray(), matching.Length));
    }
}

internal sealed class FakeTaskUnitOfWork : ITaskManagementUnitOfWork
{
    public void AddAuditEntry(TaskAuditEntry entry) { }
    public int SuccessfulSaves { get; private set; }
    public Exception? Failure { get; set; }
    public List<string> Operations { get; } = [];
    public Func<Task>? BeforeSaveCompletes { get; set; }
    public async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Failure is not null) throw Failure;
        if (BeforeSaveCompletes is not null) await BeforeSaveCompletes();
        SuccessfulSaves++;
        Operations.Add("save");
        return 1;
    }
}

/// <summary>
/// Outbox giả: ghi lại thứ tự enqueue/save/publish. <see cref="Events"/> chỉ chứa sự kiện đã được DispatchAsync
/// (tức đã qua bước lưu thành công); <see cref="Enqueued"/> chứa mọi sự kiện đã Enqueue (kể cả khi lưu thất bại).
/// </summary>
internal sealed class RecordingOutbox(FakeTaskUnitOfWork unitOfWork) : IIntegrationEventOutbox
{
    private readonly List<(IIntegrationEvent Event, Func<IIntegrationEventBus, CancellationToken, Task> Forward)> _pending = [];
    public List<IIntegrationEvent> Enqueued { get; } = [];
    public List<IIntegrationEvent> Events { get; } = [];
    public CancellationToken LastToken { get; private set; }
    public IIntegrationEventBus? ForwardTo { get; set; }

    public void Enqueue<TEvent>(TEvent @event) where TEvent : IIntegrationEvent
    {
        unitOfWork.Operations.Add("enqueue");
        Enqueued.Add(@event);
        _pending.Add((@event, (bus, ct) => bus.PublishAsync(@event, ct)));
    }

    public async Task DispatchAsync(CancellationToken cancellationToken = default)
    {
        var ops = unitOfWork.Operations;
        Assert.True(unitOfWork.SuccessfulSaves > 0, "Dispatching before successful save is forbidden.");
        Assert.True(ops.LastIndexOf("save") > ops.LastIndexOf("enqueue"),
            "Events must be enqueued BEFORE the save that persists them (same transaction).");
        LastToken = cancellationToken;
        var batch = _pending.ToArray();
        _pending.Clear();
        foreach (var (e, forward) in batch)
        {
            ops.Add("publish");
            Events.Add(e);
            if (ForwardTo is not null) await forward(ForwardTo, cancellationToken);
        }
    }
}

internal sealed class FakeProjectsApi : IProjectsModuleApi
{
    public Dictionary<(Guid, Guid), string> Roles { get; } = [];
    public Task<string?> GetMemberRoleAsync(Guid projectId, Guid userId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Roles.GetValueOrDefault((projectId, userId)));
    public Task<bool> ProjectExistsAsync(Guid projectId, CancellationToken cancellationToken = default) =>
        Task.FromResult(true);
}

internal sealed class FakeIdentityApi : IIdentityModuleApi
{
    public Task<bool> UserExistsAsync(Guid userId, CancellationToken cancellationToken = default) => Task.FromResult(true);
    public Task<IReadOnlyDictionary<Guid, UserSummary>> GetUserSummariesAsync(
        IReadOnlyCollection<Guid> ids, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<UserSummary?> GetUserSummaryAsync(Guid userId, CancellationToken cancellationToken = default) =>
        Task.FromResult<UserSummary?>(new UserSummary(userId, "member@example.test", "Member"));
}
