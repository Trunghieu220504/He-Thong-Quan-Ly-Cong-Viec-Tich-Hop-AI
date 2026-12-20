namespace TaskManagement.Domain.Entities;

public sealed class ProjectLabel
{
    public const int NameLimit = 100;

    private ProjectLabel() { }

    public ProjectLabel(Guid projectId, string name)
    {
        Id = Guid.NewGuid();
        ProjectId = projectId;
        Name = name;
    }

    public Guid Id { get; private set; }
    public Guid ProjectId { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public int Revision { get; private set; }

    public void Rename(string name)
    {
        Name = name;
        RecordUse();
    }

    public void RecordUse() => Revision++;
}
