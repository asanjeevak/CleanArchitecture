using System.Text.Json;
using Microservices.Contracts;
using Microsoft.EntityFrameworkCore;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Microservices.NotificationService;

public sealed class NotificationWorker(
    IServiceScopeFactory scopeFactory,
    INotificationDelivery delivery,
    IConfiguration configuration,
    ILogger<NotificationWorker> logger) : BackgroundService
{
    private volatile bool _connected;
    public bool IsConnected => _connected;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var connectionString = configuration["RabbitMQ:ConnectionString"];
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            logger.LogError("RabbitMQ:ConnectionString is required for notification delivery.");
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
                logger.LogError(exception, "Notification queue connection failed; reconnecting.");
                await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
            }
        }
    }

    private async Task ConsumeAsync(ConnectionFactory factory, CancellationToken cancellationToken)
    {
        await using var connection = await factory.CreateConnectionAsync(cancellationToken);
        var channelOptions = new CreateChannelOptions(publisherConfirmationsEnabled: false, publisherConfirmationTrackingEnabled: false);
        await using var channel = await connection.CreateChannelAsync(channelOptions, cancellationToken: cancellationToken);
        await channel.ExchangeDeclareAsync("microservices.dead", ExchangeType.Direct, durable: true, cancellationToken: cancellationToken);
        await DeclareQueuesAsync(channel, cancellationToken);
        await channel.BasicQosAsync(0, 1, global: false, cancellationToken);
        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += async (_, delivery) =>
        {
            try
            {
                var notification = JsonSerializer.Deserialize<NotificationRequested>(delivery.Body.Span)
                    ?? throw new JsonException("Notification event body was empty.");
                await ProcessAsync(notification, cancellationToken);
                await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "Notification event {MessageId} failed and was moved to the dead-letter queue.", delivery.BasicProperties.MessageId);
                await channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: false, cancellationToken);
            }
        };

        await channel.BasicConsumeAsync("notification-events", autoAck: false, consumer, cancellationToken);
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

    private async Task ProcessAsync(NotificationRequested notification, CancellationToken cancellationToken)
    {
        if (notification.EmailConsented && !string.IsNullOrWhiteSpace(notification.RecipientEmail))
        {
            await DeliverAsync(notification, "Email", notification.RecipientEmail,
                () => delivery.SendEmailAsync(notification.RecipientEmail, notification, cancellationToken), cancellationToken);
        }

        if (notification.SmsConsented && !string.IsNullOrWhiteSpace(notification.RecipientPhone))
        {
            await DeliverAsync(notification, "Sms", notification.RecipientPhone,
                () => delivery.SendSmsAsync(notification.RecipientPhone, notification, cancellationToken), cancellationToken);
        }
    }

    private async Task DeliverAsync(
        NotificationRequested notification,
        string channel,
        string recipient,
        Func<Task> send,
        CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NotificationDbContext>();
        var record = await db.Inbox.SingleOrDefaultAsync(
            item => item.EventId == notification.EventId && item.Channel == channel, cancellationToken);
        if (record?.Status == "Sent") return;

        if (record is null)
        {
            record = new NotificationInboxRecord
            {
                EventId = notification.EventId,
                PaymentId = notification.PaymentId,
                Channel = channel,
                Status = "Pending"
            };
            db.Inbox.Add(record);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                db.ChangeTracker.Clear();
                record = await db.Inbox.SingleAsync(item => item.EventId == notification.EventId && item.Channel == channel, cancellationToken);
                if (record.Status == "Sent") return;
            }
        }

        try
        {
            await send();
            record.Status = "Sent";
            record.SentUtc = DateTimeOffset.UtcNow;
            record.LastError = null;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            record.Status = "Failed";
            record.Attempts++;
            record.LastError = exception.GetType().Name;
            await db.SaveChangesAsync(cancellationToken);
            logger.LogWarning("Notification {EventId} for {Channel} failed to deliver to {Recipient}.", notification.EventId, channel, Mask(recipient));
            throw;
        }

        await db.SaveChangesAsync(cancellationToken);
    }


    private static string Mask(string recipient) => recipient.Contains('@')
        ? $"{recipient[..1]}***"
        : recipient.Length <= 4 ? "***" : $"***{recipient[^4..]}";

    private static async Task DeclareQueuesAsync(IChannel channel, CancellationToken cancellationToken)
    {
        var arguments = new Dictionary<string, object?>
        {
            ["x-queue-type"] = "quorum",
            ["x-dead-letter-exchange"] = "microservices.dead",
            ["x-dead-letter-routing-key"] = "notification-events.dead"
        };
        await channel.QueueDeclareAsync("notification-events", durable: true, exclusive: false, autoDelete: false,
            arguments: arguments, cancellationToken: cancellationToken);
        await channel.QueueDeclareAsync("notification-events.dead", durable: true, exclusive: false, autoDelete: false,
            arguments: new Dictionary<string, object?> { ["x-queue-type"] = "quorum" }, cancellationToken: cancellationToken);
        await channel.QueueBindAsync("notification-events.dead", "microservices.dead", "notification-events.dead", cancellationToken: cancellationToken);
    }
}