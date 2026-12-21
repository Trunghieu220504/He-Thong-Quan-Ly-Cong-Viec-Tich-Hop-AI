using TaskManagement.Domain.Entities;
using TaskManagement.Domain.Enums;

namespace TaskManagement.Tests;

public sealed class TaskCollaborationDomainTests
{
    [Fact]
    public void Task_labels_are_normalized_and_deduplicated()
    {
        var task = ProjectTask.Create(Guid.NewGuid(), "Task", null, TaskPriority.Medium, null, null,
            Guid.NewGuid(), labels: [" Backend ", "backend", "API"]).Value!;

        Assert.Equal(["api", "backend"], task.Labels);
    }

    [Fact]
    public void Comment_update_and_delete_keep_the_record_auditable()
    {
        var comment = TaskComment.Create(Guid.NewGuid(), Guid.NewGuid(), "first").Value!;
        var createdAt = comment.CreatedAtUtc;

        Assert.True(comment.Update("second").IsSuccess);
        Assert.Equal("second", comment.Body);
        Assert.True(comment.UpdatedAtUtc >= createdAt);

        comment.Delete();
        Assert.True(comment.IsDeleted);
        Assert.False(comment.Update("third").IsSuccess);
    }
}
