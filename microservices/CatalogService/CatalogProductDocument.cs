using MongoDB.Bson.Serialization.Attributes;

namespace Microservices.CatalogService;

[BsonIgnoreExtraElements]
public sealed class CatalogProductDocument
{
    [BsonId]
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Sku { get; set; } = null!;
    public string Name { get; set; } = null!;
    public long PriceMinor { get; set; }
    public string CurrencyCode { get; set; } = null!;
    public Dictionary<string, string> Attributes { get; set; } = [];
    public long Version { get; set; } = 1;
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;
}