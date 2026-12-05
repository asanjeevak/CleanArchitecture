using System.Text;
using Microsoft.EntityFrameworkCore;
using RabbitMQ.Client;

namespace Microservices.PaymentService;

public sealed class PaymentOutboxPublisher(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<PaymentOutboxPublisher> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var connectionString = configuration["RabbitMQ:ConnectionString"];
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            logger.LogWarning("Payment outbox publisher is disabled because RabbitMQ is not configured.");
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
                logger.LogError(exception, "Payment outbox delivery failed; pending events will be retried.");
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
        await channel.ExchangeDeclareAsync("payment-state-fanout", ExchangeType.Fanout, durable: true, cancellationToken: cancellationToken);
        await DeclareQueueAsync(channel, "notification-events", cancellationToken);

        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var messages = await db.Outbox.FromSqlRaw("""
            SELECT * FROM payment_outbox
            WHERE "PublishedUtc" IS NULL
              AND ("NextAttemptUtc" IS NULL OR "NextAttemptUtc" <= NOW())
            ORDER BY "CreatedUtc"
            LIMIT 20
            FOR UPDATE SKIP LOCKED
            """).ToListAsync(cancellationToken);

        foreach (var message in messages)
        {
            var destination = message.EventType switch
            {
                "PaymentStateChanged" => (Exchange: "payment-state-fanout", RoutingKey: string.Empty),
                "NotificationRequested" => (Exchange: string.Empty, RoutingKey: "notification-events"),
                _ => throw new InvalidOperationException($"Unsupported outbox event type: {message.EventType}")
            };
            var properties = new BasicProperties
            {
                ContentType = "application/json",
                MessageId = message.Id.ToString("N"),
                Type = message.EventType,
                DeliveryMode = DeliveryModes.Persistent
            };
            await channel.BasicPublishAsync(
                exchange: destination.Exchange,
                routingKey: destination.RoutingKey,
                mandatory: true,
                basicProperties: properties,
                body: Encoding.UTF8.GetBytes(message.PayloadJson),
                cancellationToken: cancellationToken);
            message.PublishedUtc = DateTimeOffset.UtcNow;
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static async Task DeclareQueueAsync(IChannel channel, string queue, CancellationToken cancellationToken)
    {
        var arguments = new Dictionary<string, object?>
        {
            ["x-queue-type"] = "quorum",
            ["x-dead-letter-exchange"] = "microservices.dead",
            ["x-dead-letter-routing-key"] = $"{queue}.dead"
        };
        await channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false,
            arguments: arguments, cancellationToken: cancellationToken);
        await channel.QueueDeclareAsync($"{queue}.dead", durable: true, exclusive: false, autoDelete: false,
            arguments: new Dictionary<string, object?> { ["x-queue-type"] = "quorum" }, cancellationToken: cancellationToken);
        await channel.QueueBindAsync($"{queue}.dead", "microservices.dead", $"{queue}.dead", cancellationToken: cancellationToken);
    }
}