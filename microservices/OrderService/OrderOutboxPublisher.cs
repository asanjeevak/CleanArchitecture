using System.Text;
using Microsoft.EntityFrameworkCore;
using RabbitMQ.Client;

namespace Microservices.OrderService;

public sealed class OrderOutboxPublisher(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<OrderOutboxPublisher> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var connectionString = configuration["RabbitMQ:ConnectionString"];
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            logger.LogError("RabbitMQ:ConnectionString is required for order event delivery.");
            return;
        }

        var factory = new ConnectionFactory { Uri = new Uri(connectionString) };
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await PublishBatchAsync(factory, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Order outbox publish failed; the event remains available for retry.");
            }

            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
        }
    }

    private async Task PublishBatchAsync(ConnectionFactory factory, CancellationToken cancellationToken)
    {
        await using var connection = await factory.CreateConnectionAsync(cancellationToken);
        var channelOptions = new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true);
        await using var channel = await connection.CreateChannelAsync(channelOptions, cancellationToken: cancellationToken);
        await channel.ExchangeDeclareAsync("microservices.dead", ExchangeType.Direct, durable: true, cancellationToken: cancellationToken);
        var queueArguments = new Dictionary<string, object?>
        {
            ["x-queue-type"] = "quorum",
            ["x-dead-letter-exchange"] = "microservices.dead",
            ["x-dead-letter-routing-key"] = "order-events.dead"
        };
        await channel.QueueDeclareAsync("order-events", durable: true, exclusive: false, autoDelete: false,
            arguments: queueArguments, cancellationToken: cancellationToken);
        await channel.QueueDeclareAsync("order-events.dead", durable: true, exclusive: false, autoDelete: false,
            arguments: new Dictionary<string, object?> { ["x-queue-type"] = "quorum" }, cancellationToken: cancellationToken);
        await channel.QueueBindAsync("order-events.dead", "microservices.dead", "order-events.dead", cancellationToken: cancellationToken);

        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OrderDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var messages = await db.Outbox.FromSqlRaw("""
            SELECT * FROM outbox
            WHERE "PublishedUtc" IS NULL
            ORDER BY "CreatedUtc"
            LIMIT 20
            FOR UPDATE SKIP LOCKED
            """).ToListAsync(cancellationToken);

        foreach (var message in messages)
        {
            var properties = new BasicProperties
            {
                ContentType = "application/json",
                MessageId = message.Id.ToString("N"),
                Type = message.EventType,
                DeliveryMode = DeliveryModes.Persistent
            };
            await channel.BasicPublishAsync("", "order-events", mandatory: true, basicProperties: properties,
                body: Encoding.UTF8.GetBytes(message.PayloadJson), cancellationToken: cancellationToken);
            message.PublishedUtc = DateTimeOffset.UtcNow;
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}