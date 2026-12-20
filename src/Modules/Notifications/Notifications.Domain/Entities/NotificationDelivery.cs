namespace Notifications.Domain.Entities;

public enum NotificationChannel
{
    SignalR,
    Email
}

public sealed class NotificationDelivery
{
    public Guid Id { get; private set; }
    public Guid NotificationId { get; private set; }
    public Notification Notification { get; private set; } = null!;
    public NotificationChannel Channel { get; private set; }
    public DateTime NextAttemptAtUtc { get; private set; }
    public int FailedAttempts { get; private set; }
    public DateTime? CompletedAtUtc { get; private set; }
    public DateTime? AbandonedAtUtc { get; private set; }
    public string? LastError { get; private set; }
    public Guid? LeaseId { get; private set; }
    public DateTime? LeaseUntilUtc { get; private set; }

    private NotificationDelivery() { }

    public static NotificationDelivery Create(Notification notification, NotificationChannel channel, DateTime utcNow) =>
        new()
        {
            Id = Guid.NewGuid(),
            NotificationId = notification.Id,
            Notification = notification,
            Channel = channel,
            NextAttemptAtUtc = utcNow
        };

    public void Complete(DateTime utcNow)
    {
        CompletedAtUtc = utcNow;
        LastError = null;
        ReleaseLease();
    }

    public void Fail(DateTime utcNow, string error, int maxAttempts, TimeSpan retryDelay, bool permanent)
    {
        FailedAttempts++;
        LastError = error.Length <= 1000 ? error : error[..1000];
        if (permanent || FailedAttempts >= maxAttempts)
            AbandonedAtUtc = utcNow;
        else
            NextAttemptAtUtc = utcNow + retryDelay;
        ReleaseLease();
    }

    private void ReleaseLease()
    {
        LeaseId = null;
        LeaseUntilUtc = null;
    }
}
