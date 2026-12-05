using MongoDB.Driver;

namespace Microservices.CatalogService;

public sealed class CatalogIndexInitializer(IMongoCollection<CatalogProductDocument> products) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        var index = new CreateIndexModel<CatalogProductDocument>(
            Builders<CatalogProductDocument>.IndexKeys.Ascending(product => product.Sku),
            new CreateIndexOptions { Name = "ux_catalog_products_sku", Unique = true });
        return products.Indexes.CreateOneAsync(index, cancellationToken: cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}