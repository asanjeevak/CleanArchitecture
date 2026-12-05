namespace Microservices.PaymentService;

public sealed class PaymentAttemptRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrderId { get; set; }
    public string IdempotencyKey { get; set; } = null!;
    public string RequestHash { get; set; } = null!;
    public long AmountMinor { get; set; }
    public string CurrencyCode { get; set; } = null!;
    public string Gateway { get; set; } = null!;
    public string Method { get; set; } = null!;
    public string Status { get; set; } = "Creating";
    public string? GatewayReference { get; set; }
    public string? GatewayPaymentReference { get; set; }
    public string? CheckoutUrl { get; set; }
    public string? RecipientEmail { get; set; }
    public string? RecipientPhone { get; set; }
    public bool EmailConsented { get; set; }
    public bool SmsConsented { get; set; }
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class PaymentRefundRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PaymentId { get; set; }
    public string IdempotencyKey { get; set; } = null!;
    public string RequestHash { get; set; } = null!;
    public long AmountMinor { get; set; }
    public string CurrencyCode { get; set; } = null!;
    public string Status { get; set; } = "Creating";
    public string? GatewayRefundReference { get; set; }
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class WebhookInboxRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Gateway { get; set; } = null!;
    public string EventId { get; set; } = null!;
    public string EventType { get; set; } = null!;
    public string BodySha256 { get; set; } = null!;
    public DateTimeOffset ReceivedUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class PaymentOutboxRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string EventType { get; set; } = null!;
    public string PayloadJson { get; set; } = null!;
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? PublishedUtc { get; set; }
    public int Attempts { get; set; }
    public DateTimeOffset? NextAttemptUtc { get; set; }
    public string? LastError { get; set; }
}