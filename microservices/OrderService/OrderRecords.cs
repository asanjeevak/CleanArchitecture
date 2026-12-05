namespace Microservices.OrderService;

public sealed class OrderRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CustomerId { get; set; }
    public string IdempotencyKey { get; set; } = null!;
    public string RequestHash { get; set; } = null!;
    public string? RecipientEmail { get; set; }
    public string? RecipientPhone { get; set; }
    public bool EmailNotificationsConsented { get; set; }
    public bool SmsNotificationsConsented { get; set; }
    public string CurrencyCode { get; set; } = null!;
    public long TotalMinor { get; set; }
    public string Status { get; set; } = "PendingPayment";
    public Guid? PaymentId { get; set; }
    public DateTimeOffset? PaidUtc { get; set; }
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public List<OrderLineRecord> Items { get; set; } = [];
}

public sealed class OrderLineRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrderId { get; set; }
    public string ProductId { get; set; } = null!;
    public string ProductName { get; set; } = null!;
    public long UnitPriceMinor { get; set; }
    public string CurrencyCode { get; set; } = null!;
    public int Quantity { get; set; }
    public long CatalogVersion { get; set; }
}

public sealed class InventoryRecord
{
    public string ProductId { get; set; } = null!;
    public int AvailableQuantity { get; set; }
}

public sealed class OutboxRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string EventType { get; set; } = null!;
    public string PayloadJson { get; set; } = null!;
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? PublishedUtc { get; set; }
    public int Attempts { get; set; }
    public string? LastError { get; set; }
}

public sealed class PaymentInboxRecord
{
    public Guid EventId { get; set; }
    public Guid OrderId { get; set; }
    public Guid PaymentId { get; set; }
    public string Status { get; set; } = null!;
    public DateTimeOffset ReceivedUtc { get; set; } = DateTimeOffset.UtcNow;
}