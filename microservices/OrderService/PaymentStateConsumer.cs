using System.Text.Json;
using Microservices.Contracts;
using Microsoft.EntityFrameworkCore;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Microservices.OrderService;

public sealed class PaymentStateConsumer(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<PaymentStateConsumer> logger) : BackgroundService
{
    private volatile bool _connected;

    public bool IsConnected => _connected;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var connectionString = configuration["RabbitMQ:ConnectionString"];
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            logger.LogError("RabbitMQ:ConnectionString is required for payment-state consumption.");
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
                logger.LogError(exception, "Payment-state consumer disconnected; reconnecting.");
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
        const string queue = "payment-state-events.order";
        await channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false,
            arguments: QueueArguments(queue), cancellationToken: cancellationToken);
        await channel.QueueDeclareAsync($"{queue}.dead", durable: true, exclusive: false, autoDelete: false,
            arguments: new Dictionary<string, object?> { ["x-queue-type"] = "quorum" }, cancellationToken: cancellationToken);
        await channel.QueueBindAsync($"{queue}.dead", "microservices.dead", $"{queue}.dead", cancellationToken: cancellationToken);
        await channel.QueueBindAsync(queue, "payment-state-fanout", string.Empty, cancellationToken: cancellationToken);
        await channel.BasicQosAsync(0, 1, global: false, cancellationToken);
        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += async (_, delivery) =>
        {
            try
            {
                if (delivery.BasicProperties.Type != "PaymentStateChanged")
                    throw new InvalidDataException("Unsupported payment-state event type.");
                var payment = JsonSerializer.Deserialize<PaymentStateChanged>(delivery.Body.Span)
                    ?? throw new JsonException("Payment-state event body was empty.");
                await ApplyAsync(payment, cancellationToken);
                await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "Payment state event {MessageId} failed and was dead-lettered.", delivery.BasicProperties.MessageId);
                await channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: false, cancellationToken);
            }
        };

        await channel.BasicConsumeAsync(queue, autoAck: false, consumer, cancellationToken);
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

    private async Task ApplyAsync(PaymentStateChanged payment, CancellationToken cancellationToken)
    {
        if (payment.EventId == Guid.Empty || payment.OrderId == Guid.Empty || payment.PaymentId == Guid.Empty || payment.AmountMinor <= 0)
            throw new InvalidDataException("Payment event has invalid identifiers or amount.");

        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OrderDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (await db.PaymentInbox.AnyAsync(message => message.EventId == payment.EventId, cancellationToken)) return;

        var order = await db.Orders.Include(item => item.Items)
            .SingleOrDefaultAsync(item => item.Id == payment.OrderId, cancellationToken);
        if (order is null) throw new InvalidDataException("Payment event references an unknown order.");
        if (order.TotalMinor != payment.AmountMinor || order.CurrencyCode != payment.CurrencyCode)
            throw new InvalidDataException("Payment amount/currency does not match the order snapshot.");

        switch (payment.Status)
        {
            case "Captured" when order.Status == "PendingPayment":
                order.Status = "Paid";
                order.PaymentId = payment.PaymentId;
                order.PaidUtc = payment.OccurredUtc;
                break;
            case "Failed" when order.Status == "PendingPayment":
                await RestoreInventoryAsync(db, order, cancellationToken);
                order.Status = "PaymentFailed";
                order.PaymentId = payment.PaymentId;
                break;
            case "RefundPending" when order.Status == "Paid":
                order.Status = "RefundPending";
                break;
            case "Refunded" when order.Status is "Paid" or "RefundPending":
                order.Status = "Refunded";
                break;
            case "Captured" when order.Status == "RefundPending":
                order.Status = "Paid";
                break;
            case "Captured" when order.Status == "PaymentFailed":
                order.Status = "PaymentReconciliationRequired";
                order.PaymentId = payment.PaymentId;
                break;
            case "Disputed" when order.Status is "Paid" or "RefundPending":
                order.Status = "Disputed";
                break;
            default:
                if (order.PaymentId is not null && order.PaymentId != payment.PaymentId)
                    throw new InvalidDataException("Order received a payment event from a different payment attempt.");
                break;
        }

        db.PaymentInbox.Add(new PaymentInboxRecord
        {
            EventId = payment.EventId,
            OrderId = payment.OrderId,
            PaymentId = payment.PaymentId,
            Status = payment.Status,
            ReceivedUtc = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static async Task RestoreInventoryAsync(OrderDbContext db, OrderRecord order, CancellationToken cancellationToken)
    {
        foreach (var line in order.Items.OrderBy(item => item.ProductId, StringComparer.Ordinal))
        {
            var affected = await db.Inventory
                .Where(stock => stock.ProductId == line.ProductId && stock.AvailableQuantity <= int.MaxValue - line.Quantity)
                .ExecuteUpdateAsync(setters => setters.SetProperty(
                    stock => stock.AvailableQuantity,
                    stock => stock.AvailableQuantity + line.Quantity), cancellationToken);
            if (affected != 1)
                throw new InvalidDataException("Inventory could not be restored after definitive payment failure.");
        }
    }

    private static Dictionary<string, object?> QueueArguments(string queue) => new()
    {
        ["x-queue-type"] = "quorum",
        ["x-dead-letter-exchange"] = "microservices.dead",
        ["x-dead-letter-routing-key"] = $"{queue}.dead"
    };
}