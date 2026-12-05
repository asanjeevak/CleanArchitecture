namespace Microservices.NotificationService;

public sealed class NotificationInboxRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid EventId { get; set; }
    public Guid PaymentId { get; set; }
    public string Channel { get; set; } = null!;
    public string Status { get; set; } = "Pending";
    public int Attempts { get; set; }
    public string? LastError { get; set; }
    public DateTimeOffset ReceivedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? SentUtc { get; set; }
}