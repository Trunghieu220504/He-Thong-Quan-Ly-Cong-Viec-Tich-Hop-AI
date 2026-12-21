using SharedKernel;

namespace Projects.Domain.Entities;

public enum MilestoneStatus
{
    Planned,
    InProgress,
    Completed
}

public sealed class ProjectMilestone : Entity<Guid>
{
    public Guid ProjectId { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public DateTime DueDate { get; private set; }
    public MilestoneStatus Status { get; private set; }
    public Guid[] TaskIds { get; private set; } = [];

    private ProjectMilestone() { }

    internal static ProjectMilestone Create(Guid projectId, string name, DateTime dueDate, MilestoneStatus status, Guid[] taskIds)
    {
        var milestone = new ProjectMilestone { Id = Guid.NewGuid(), ProjectId = projectId };
        milestone.Update(name, dueDate, status, taskIds);
        return milestone;
    }

    internal void Update(string name, DateTime dueDate, MilestoneStatus status, Guid[] taskIds)
    {
        Name = name.Trim();
        DueDate = Project.AsUtc(dueDate)!.Value;
        Status = status;
        TaskIds = taskIds;
    }
}
