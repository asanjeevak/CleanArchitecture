using System.Net;
using Amazon;
using Amazon.SimpleEmailV2;
using Amazon.SimpleEmailV2.Model;
using Amazon.SimpleNotificationService;
using Amazon.SimpleNotificationService.Model;
using Azure.Communication.Email;
using Azure.Communication.Sms;
using Azure.Core;
using Azure.Identity;
using Azure;
using Microservices.Contracts;

namespace Microservices.NotificationService;

public interface INotificationDelivery
{
    Task SendEmailAsync(string recipient, NotificationRequested notification, CancellationToken cancellationToken);
    Task SendSmsAsync(string recipient, NotificationRequested notification, CancellationToken cancellationToken);
}

public sealed class NotificationDelivery(IConfiguration configuration, ILogger<NotificationDelivery> logger) : INotificationDelivery
{
    public async Task SendEmailAsync(string recipient, NotificationRequested notification, CancellationToken cancellationToken)
    {
        var (subject, body) = BuildMessage(notification);
        switch (configuration["Notification:Provider"] ?? "Console")
        {
            case "Console":
                logger.LogInformation("Local email notification {EventId} to {Recipient}: {Subject}",
                    notification.EventId, MaskEmail(recipient), subject);
                return;
            case "Aws":
                await SendAwsEmailAsync(recipient, subject, body, cancellationToken);
                return;
            case "Azure":
                await SendAzureEmailAsync(recipient, subject, body, cancellationToken);
                return;
            default:
                throw new InvalidOperationException("Notification:Provider must be Console, Aws, or Azure.");
        }
    }

    public async Task SendSmsAsync(string recipient, NotificationRequested notification, CancellationToken cancellationToken)
    {
        var (_, body) = BuildMessage(notification);
        var text = body.Length <= 240 ? body : string.Concat(body.AsSpan(0, 237), "...");
        switch (configuration["Notification:Provider"] ?? "Console")
        {
            case "Console":
                logger.LogInformation("Local SMS notification {EventId} to {Recipient}: {Message}",
                    notification.EventId, MaskPhone(recipient), text);
                return;
            case "Aws":
                var sns = new AmazonSimpleNotificationServiceClient(RegionEndpoint.GetBySystemName(
                    configuration["AWS:Region"] ?? "us-east-1"));
                await sns.PublishAsync(new PublishRequest { PhoneNumber = recipient, Message = text }, cancellationToken);
                return;
            case "Azure":
                var smsEndpoint = Required("AzureCommunication:Endpoint");
                var smsSender = Required("AzureCommunication:SmsSender");
                var credentials = new DefaultAzureCredential();
                var smsClient = new SmsClient(new Uri(smsEndpoint), credentials);
                await smsClient.SendAsync(from: smsSender, to: recipient, message: text, cancellationToken: cancellationToken);
                return;
            default:
                throw new InvalidOperationException("Notification:Provider must be Console, Aws, or Azure.");
        }
    }

    private async Task SendAwsEmailAsync(string recipient, string subject, string body, CancellationToken cancellationToken)
    {
        var sender = Required("AWS:SesFromAddress");
        var client = new AmazonSimpleEmailServiceV2Client(RegionEndpoint.GetBySystemName(
            configuration["AWS:Region"] ?? "us-east-1"));
        await client.SendEmailAsync(new SendEmailRequest
        {
            FromEmailAddress = sender,
            Destination = new Destination { ToAddresses = [recipient] },
            Content = new Amazon.SimpleEmailV2.Model.EmailContent
            {
                Simple = new Message
                {
                    Subject = new Content { Data = subject, Charset = "UTF-8" },
                    Body = new Body { Text = new Content { Data = body, Charset = "UTF-8" } }
                }
            }
        }, cancellationToken);
    }

    private async Task SendAzureEmailAsync(string recipient, string subject, string body, CancellationToken cancellationToken)
    {
        var endpoint = Required("AzureCommunication:Endpoint");
        var sender = Required("AzureCommunication:EmailSender");
        var client = new EmailClient(new Uri(endpoint), new DefaultAzureCredential());
        var content = new Azure.Communication.Email.EmailContent(subject)
        {
            PlainText = body,
            Html = $"<html><body><p>{WebUtility.HtmlEncode(body)}</p></body></html>"
        };
        var message = new EmailMessage(sender, recipient, content);
        await client.SendAsync(WaitUntil.Started, message, cancellationToken);
    }

    private string Required(string key) =>
        configuration[key] is { Length: > 0 } value ? value : throw new InvalidOperationException($"{key} is required.");

    private static (string Subject, string Body) BuildMessage(NotificationRequested notification)
    {
        var amount = string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"{notification.AmountMinor / 100m:0.00} {notification.CurrencyCode}");
        var subject = notification.Status switch
        {
            "Captured" => "Payment received",
            "Failed" => "Payment not completed",
            "Refunded" => "Refund completed",
            "RefundPending" => "Refund requested",
            "Disputed" => "Payment dispute update",
            _ => "Payment status update"
        };
        return (subject, $"Order {notification.OrderId:N}: {subject.ToLowerInvariant()} for {amount}.");
    }

    private static string MaskEmail(string email)
    {
        var separator = email.IndexOf('@');
        return separator <= 1 ? "***" : $"{email[0]}***{email[separator..]}";
    }

    private static string MaskPhone(string phone) => phone.Length <= 4 ? "***" : $"***{phone[^4..]}";
}