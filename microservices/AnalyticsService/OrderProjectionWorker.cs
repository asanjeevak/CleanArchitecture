using System.Text.Json;
using Microservices.Contracts;
using MongoDB.Driver;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Microservices.AnalyticsService;

public sealed class OrderProjectionWorker(
    IMongoCollection<OrderProjectionDocument> projections,
    IConfiguration configuration,
    ILogger<OrderProjectionWorker> logger) : BackgroundService
{
    private volatile bool _connected;
    public bool IsConnected => _connected;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var connectionString = configuration["RabbitMQ:ConnectionString"];
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            logger.LogError("RabbitMQ:ConnectionString is required for the order projection pipeline.");
            return;
        }

        var factory = new ConnectionFactory { Uri = new Uri(connectionString) };
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ConsumeAsync(factory, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                _connected = false;
                logger.LogError(exception, "Order projection consumer disconnected; reconnecting.");
                await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
            }
        }
    }

    private async Task ConsumeAsync(ConnectionFactory factory, CancellationToken cancellationToken)
    {
        await using var connection = await factory.CreateConnectionAsync(cancellationToken);
        var options = new CreateChannelOptions(publisherConfirmationsEnabled: false, publisherConfirmationTrackingEnabled: false);
        await using var channel = await connection.CreateChannelAsync(options, cancellationToken: cancellationToken);
        await channel.ExchangeDeclareAsync("microservices.dead", ExchangeType.Direct, durable: true, cancellationToken: cancellationToken);
        await channel.ExchangeDeclareAsync("payment-state-fanout", ExchangeType.Fanout, durable: true, cancellationToken: cancellationToken);
        await channel.QueueDeclareAsync("order-events", durable: true, exclusive: false, autoDelete: false,
            arguments: QueueArguments("order-events"), cancellationToken: cancellationToken);
        const string paymentQueue = "payment-state-events.analytics";
        await channel.QueueDeclareAsync(paymentQueue, durable: true, exclusive: false, autoDelete: false,
            arguments: QueueArguments(paymentQueue), cancellationToken: cancellationToken);
        await channel.QueueDeclareAsync($"{paymentQueue}.dead", durable: true, exclusive: false, autoDelete: false,
            arguments: new Dictionary<string, object?> { ["x-queue-type"] = "quorum" }, cancellationToken: cancellationToken);
        await channel.QueueBindAsync($"{paymentQueue}.dead", "microservices.dead", $"{paymentQueue}.dead", cancellationToken: cancellationToken);
        await channel.QueueBindAsync(paymentQueue, "payment-state-fanout", string.Empty, cancellationToken: cancellationToken);
        await channel.BasicQosAsync(0, 1, global: false, cancellationToken);

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += async (_, delivery) =>
        {
            try
            {
                if (delivery.BasicProperties.Type != "OrderPlaced")
                    throw new InvalidDataException("Unsupported event type.");
                var order = JsonSerializer.Deserialize<OrderSummary>(delivery.Body.Span)
                    ?? throw new JsonException("Order event body was empty.");
                Validate(order);
                await ProjectAsync(order, cancellationToken);
                await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "Order event {MessageId} failed data-quality validation or projection and was dead-lettered.",
                    delivery.BasicProperties.MessageId);
                await channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: false, cancellationToken);
            }
        };

        await channel.BasicConsumeAsync("order-events", autoAck: false, consumer, cancellationToken);
        var paymentConsumer = new AsyncEventingBasicConsumer(channel);
        paymentConsumer.ReceivedAsync += async (_, delivery) =>
        {
            try
            {
                if (delivery.BasicProperties.Type != "PaymentStateChanged")
                    throw new InvalidDataException("Unsupported payment event type.");
                var payment = JsonSerializer.Deserialize<PaymentStateChanged>(delivery.Body.Span)
                    ?? throw new JsonException("Payment event body was empty.");
                await ProjectPaymentAsync(payment, cancellationToken);
                await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "Payment event {MessageId} failed projection and was dead-lettered.",
                    delivery.BasicProperties.MessageId);
                await channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: false, cancellationToken);
            }
        };
        await channel.BasicConsumeAsync(paymentQueue, autoAck: false, paymentConsumer, cancellationToken);
        _connected = true;
        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }
        finally
        {
            _connected = false;
        }
    }

    private async Task ProjectAsync(OrderSummary order, CancellationToken cancellationToken)
    {
        var orderId = order.Id.ToString("N");
        var projectionLines = order.Items.Select(item => new OrderLineProjection
        {
            ProductId = item.ProductId,
            ProductName = item.ProductName,
            UnitPriceMinor = item.UnitPriceMinor,
            CurrencyCode = item.CurrencyCode,
            Quantity = item.Quantity,
            CatalogVersion = item.CatalogVersion
        }).ToList();
        var update = Builders<OrderProjectionDocument>.Update
            .Set(item => item.CurrencyCode, order.CurrencyCode)
            .Set(item => item.TotalMinor, order.TotalMinor)
            .Set(item => item.Status, order.Status)
            .Set(item => item.CreatedUtc, order.CreatedUtc)
            .Set(item => item.ProjectedUtc, DateTimeOffset.UtcNow)
            .Set(item => item.Lines, projectionLines);
        await projections.UpdateOneAsync(item => item.OrderId == orderId, update,
            new UpdateOptions { IsUpsert = true }, cancellationToken);
    }

    private Task ProjectPaymentAsync(PaymentStateChanged payment, CancellationToken cancellationToken)
    {
        var orderId = payment.OrderId.ToString("N");
        var update = Builders<OrderProjectionDocument>.Update
            .Set(item => item.PaymentStatus, payment.Status)
            .Set(item => item.PaymentUpdatedUtc, payment.OccurredUtc)
            .Set(item => item.ProjectedUtc, DateTimeOffset.UtcNow);
        return projections.UpdateOneAsync(item => item.OrderId == orderId, update,
            new UpdateOptions { IsUpsert = true }, cancellationToken);
    }

    private static void Validate(OrderSummary order)
    {
        if (order.Id == Guid.Empty || order.CustomerId == Guid.Empty || order.TotalMinor <= 0 ||
            order.Items.Count is < 1 or > 50 || string.IsNullOrWhiteSpace(order.CurrencyCode))
            throw new InvalidDataException("Order projection has invalid required fields.");
        if (order.Items.Any(item => item.Quantity is < 1 or > 1000 || item.UnitPriceMinor <= 0 || item.CurrencyCode != order.CurrencyCode))
            throw new InvalidDataException("Order projection has invalid line values or inconsistent currency.");

        var calculated = order.Items.Aggregate(0L, (total, item) => checked(total + checked(item.UnitPriceMinor * item.Quantity)));
        if (calculated != order.TotalMinor)
            throw new InvalidDataException("Order total does not reconcile with its line snapshots.");
    }

    private static Dictionary<string, object?> QueueArguments(string queue) => new()
    {
        ["x-queue-type"] = "quorum",
        ["x-dead-letter-exchange"] = "microservices.dead",
        ["x-dead-letter-routing-key"] = $"{queue}.dead"
    };
}