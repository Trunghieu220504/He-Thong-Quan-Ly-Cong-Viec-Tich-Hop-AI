namespace Sprints.Contracts;

public sealed record ActiveSprintOverview(
    Guid Id,
    string Name,
    DateTime? StartDate,
    DateTime? EndDate,
    int TotalTasks,
    int CompletedTasks,
    int RemainingTasks);

public interface ISprintsModuleApi
{
    Task<ActiveSprintOverview?> GetActiveSprintOverviewAsync(
        Guid projectId,
        CancellationToken cancellationToken = default);
}

public enum SprintProgressReason
{
    Observed,
    TaskAdded,
    TaskRemoved,
    TaskStatusChanged,
    TaskDeleted,
    SprintCompleted
}

public sealed record SprintDailyPoint(DateOnly Date, DateTime ObservedAtUtc, int Total, int Completed, int Remaining);
public sealed record SprintScopeChange(DateTime ObservedAtUtc, Guid TaskId, SprintProgressReason Reason, int Total);
public sealed record SprintProgressReport(Guid SprintId, string TimeZone, DateTime AsOfUtc,
    IReadOnlyList<SprintDailyPoint> Points, IReadOnlyList<SprintScopeChange> ScopeChanges);
public sealed record SprintAssigneeWorkload(Guid? AssigneeId, int Tasks, int RemainingTasks,
    double? RemainingHours, int WorkItemsWithUnknownHours);
public sealed record SprintWorkloadReport(Guid SprintId, DateTime AsOfUtc, IReadOnlyList<SprintAssigneeWorkload> Assignees);
public sealed record ProjectSprintDailyPoint(Guid SprintId, string SprintName, SprintDailyPoint Point);

public interface ISprintProgressReadApi
{
    Task<SprintProgressReport> GetProgressAsync(Guid sprintId, TimeZoneInfo timeZone,
        DateTimeOffset asOf, CancellationToken ct = default);
    Task<SprintWorkloadReport?> GetWorkloadAsync(Guid sprintId, CancellationToken ct = default);
    Task<IReadOnlyList<ProjectSprintDailyPoint>> GetProjectDailyPointsAsync(Guid projectId, TimeZoneInfo timeZone,
        DateTime fromUtc, DateTime untilUtc, CancellationToken ct = default);
}
