using System.Security.Cryptography;
using System.Text;

namespace Microservices.Contracts;

public sealed record CatalogProduct(
    string Id,
    string Sku,
    string Name,
    long PriceMinor,
    string CurrencyCode,
    IReadOnlyDictionary<string, string> Attributes,
    long Version);

public sealed record CreateCatalogProductRequest(
    string Sku,
    string Name,
    long PriceMinor,
    string CurrencyCode,
    IReadOnlyDictionary<string, string> Attributes);

public sealed record UpdateCatalogProductRequest(
    long ExpectedVersion,
    string Name,
    long PriceMinor,
    string CurrencyCode,
    IReadOnlyDictionary<string, string> Attributes);

public sealed record OrderItemRequest(string ProductId, int Quantity, long CatalogVersion);

public sealed record CreateCustomerProfileRequest(
    string Name,
    string Email,
    string Phone,
    bool EmailNotificationsConsented,
    bool SmsNotificationsConsented);

public sealed record CustomerProfile(
    Guid Id,
    string Name,
    string Email,
    string Phone,
    bool EmailNotificationsConsented,
    bool SmsNotificationsConsented,
    long Version);

public sealed record PlaceOrderRequest(Guid CustomerId, IReadOnlyList<OrderItemRequest> Items);

public sealed record CreatePaymentSessionRequest(string Gateway, string Method);

public sealed record OrderItemSnapshot(
    string ProductId,
    string ProductName,
    long UnitPriceMinor,
    string CurrencyCode,
    int Quantity,
    long CatalogVersion);

public sealed record OrderSummary(
    Guid Id,
    Guid CustomerId,
    string Status,
    string CurrencyCode,
    long TotalMinor,
    IReadOnlyList<OrderItemSnapshot> Items,
    DateTimeOffset CreatedUtc);

public sealed record CreatePaymentRequest(
    Guid OrderId,
    string IdempotencyKey,
    long AmountMinor,
    string CurrencyCode,
    string Gateway,
    string Method,
    string SuccessUrl,
    string CancelUrl,
    string? RecipientEmail = null,
    string? RecipientPhone = null,
    bool EmailNotificationsConsented = false,
    bool SmsNotificationsConsented = false);

public sealed record PaymentSession(
    Guid Id,
    Guid OrderId,
    string Status,
    string Gateway,
    string? CheckoutUrl,
    string CurrencyCode,
    long AmountMinor);

public sealed record CreateRefundRequest(string IdempotencyKey);

public sealed record RefundSession(
    Guid Id,
    Guid PaymentId,
    string Status,
    long AmountMinor,
    string CurrencyCode,
    string? GatewayRefundReference);

public sealed record PaymentStateChanged(
    Guid EventId,
    Guid PaymentId,
    Guid OrderId,
    string Status,
    long AmountMinor,
    string CurrencyCode,
    DateTimeOffset OccurredUtc);

public sealed record NotificationRequested(
    Guid EventId,
    Guid PaymentId,
    Guid OrderId,
    string Status,
    string RecipientEmail,
    string? RecipientPhone,
    bool EmailConsented,
    bool SmsConsented,
    string CurrencyCode,
    long AmountMinor,
    DateTimeOffset OccurredUtc);

public static class ServiceRequestSignature
{
    public static string Create(string method, string pathAndQuery, long timestamp, ReadOnlySpan<byte> body, string secret)
    {
        var bodyHash = Convert.ToHexStringLower(SHA256.HashData(body));
        var canonical = $"{method.ToUpperInvariant()}\n{pathAndQuery}\n{timestamp}\n{bodyHash}";
        var digest = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(canonical));
        return Convert.ToHexStringLower(digest);
    }

    public static bool Verify(
        string method,
        string pathAndQuery,
        long timestamp,
        ReadOnlySpan<byte> body,
        string signature,
        string secret,
        TimeSpan? allowedClockSkew = null)
    {
        var skew = allowedClockSkew ?? TimeSpan.FromMinutes(2);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var maximumSkewSeconds = (long)skew.TotalSeconds;
        if (timestamp < now - maximumSkewSeconds || timestamp > now + maximumSkewSeconds)
        {
            return false;
        }

        try
        {
            var expected = Convert.FromHexString(Create(method, pathAndQuery, timestamp, body, secret));
            var supplied = Convert.FromHexString(signature);
            return expected.Length == supplied.Length && CryptographicOperations.FixedTimeEquals(expected, supplied);
        }
        catch (FormatException)
        {
            return false;
        }
    }
}