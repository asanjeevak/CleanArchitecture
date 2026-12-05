using MongoDB.Driver;

namespace Microservices.AnalyticsService;

public sealed class ProjectionIndexInitializer(IMongoCollection<OrderProjectionDocument> projections) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        var index = new CreateIndexModel<OrderProjectionDocument>(
            Builders<OrderProjectionDocument>.IndexKeys.Ascending(item => item.CreatedUtc)
                .Ascending(item => item.CurrencyCode),
            new CreateIndexOptions { Name = "ix_order_projection_created_currency" });
        return projections.Indexes.CreateOneAsync(index, cancellationToken: cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}