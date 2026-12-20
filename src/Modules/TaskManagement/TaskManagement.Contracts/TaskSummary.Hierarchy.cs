namespace TaskManagement.Contracts;

public sealed partial record TaskSummary
{
    public Guid? ParentTaskId { get; init; }
}
