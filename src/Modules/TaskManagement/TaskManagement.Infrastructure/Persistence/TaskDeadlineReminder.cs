namespace TaskManagement.Infrastructure.Persistence;

internal sealed record TaskDeadlineReminder(Guid TaskId, DateOnly ReminderDate);
