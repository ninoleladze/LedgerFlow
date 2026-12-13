namespace LedgerFlow.Notifications.Api.Data;

public enum NotificationKind
{
    PaymentSent = 0,
    PaymentReceived = 1,
    PaymentFailed = 2,
}

public sealed class Notification
{
    public Guid Id { get; set; }
    public Guid PaymentId { get; set; }
    public Guid AccountId { get; set; }
    public NotificationKind Kind { get; set; }
    public string Message { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
}
