using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TaskManagement.Application.Abstractions;
using TaskManagement.Domain.Entities;
using TaskManagement.Infrastructure.Persistence;

namespace TaskManagement.Infrastructure.Attachments;

internal sealed class TaskAttachmentCleanup(
    IServiceScopeFactory scopes, ITaskAttachmentStorage storage, ILogger<TaskAttachmentCleanup> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!storage.IsConfigured)
            return;

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try
            {
                await RemovePendingAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Unable to process the task attachment cleanup queue.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task RemovePendingAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TaskManagementDbContext>();
        var abandonedBefore = DateTime.UtcNow.AddHours(-1);
        var deletedTasks = db.Tasks.IgnoreQueryFilters().Where(task => task.IsDeleted);
        var pending = await db.Set<TaskAttachment>()
            .Where(row => row.State == TaskAttachmentState.DeletePending ||
                (row.State == TaskAttachmentState.UploadPending && row.CreatedAtUtc < abandonedBefore) ||
                (row.State == TaskAttachmentState.Ready && deletedTasks.Any(task => task.Id == row.TaskId)))
            .OrderBy(row => row.CreatedAtUtc).Take(100).ToListAsync(ct);

        foreach (var row in pending)
        {
            try
            {
                if (row.State != TaskAttachmentState.DeletePending)
                {
                    row.MarkForDeletion();
                    await db.SaveChangesAsync(ct);
                }
                await storage.DeleteAsync(row.ObjectKey, ct);
                db.Remove(row);
                await db.SaveChangesAsync(ct);
            }
            catch (TaskAttachmentStorageException)
            {
                logger.LogWarning("Task attachment {AttachmentId} remains queued for deletion.", row.Id);
            }
            catch (TaskConcurrencyException)
            {
                db.Entry(row).State = EntityState.Detached;
            }
        }
    }
}
