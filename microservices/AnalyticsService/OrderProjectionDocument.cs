using MongoDB.Bson.Serialization.Attributes;

namespace Microservices.AnalyticsService;

[BsonIgnoreExtraElements]
public sealed class OrderProjectionDocument
{
    [BsonId]
    public string OrderId { get; set; } = null!;

    public string CurrencyCode { get; set; } = null!;
    public long TotalMinor { get; set; }
    public string Status { get; set; } = null!;
    public string? PaymentStatus { get; set; }
    public DateTimeOffset? PaymentUpdatedUtc { get; set; }
    public DateTimeOffset CreatedUtc { get; set; }
    public DateTimeOffset ProjectedUtc { get; set; }
    public List<OrderLineProjection> Lines { get; set; } = [];
}

public sealed class OrderLineProjection
{
    public string ProductId { get; set; } = null!;
    public string ProductName { get; set; } = null!;
    public long UnitPriceMinor { get; set; }
    public string CurrencyCode { get; set; } = null!;
    public int Quantity { get; set; }
    public long CatalogVersion { get; set; }
}