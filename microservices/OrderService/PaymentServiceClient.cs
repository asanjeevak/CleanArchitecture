using System.Net.Http.Json;
using System.Text.Json;
using Microservices.Contracts;

namespace Microservices.OrderService;

public sealed class PaymentServiceClient(HttpClient httpClient, IConfiguration configuration)
{
    public async Task<PaymentSession> CreateSessionAsync(CreatePaymentRequest request, CancellationToken cancellationToken)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(request);
        using var message = CreateSignedRequest(HttpMethod.Post, "/internal/payments", body);
        using var response = await httpClient.SendAsync(message, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException("Payment service is unavailable or rejected the request.", null, response.StatusCode);
        }

        return (await response.Content.ReadFromJsonAsync<PaymentSession>(cancellationToken: cancellationToken))
            ?? throw new HttpRequestException("Payment service returned an empty response.");
    }

    public async Task<PaymentSession?> GetByOrderIdAsync(Guid orderId, CancellationToken cancellationToken)
    {
        using var message = CreateSignedRequest(HttpMethod.Get, $"/internal/payments/by-order/{orderId}", []);
        using var response = await httpClient.SendAsync(message, cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException("Payment service is unavailable.", null, response.StatusCode);
        }

        return await response.Content.ReadFromJsonAsync<PaymentSession>(cancellationToken: cancellationToken);
    }

    public async Task<RefundSession> CreateFullRefundAsync(Guid paymentId, string idempotencyKey, CancellationToken cancellationToken)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(new CreateRefundRequest(idempotencyKey));
        using var message = CreateSignedRequest(HttpMethod.Post, $"/internal/payments/{paymentId}/refund", body);
        using var response = await httpClient.SendAsync(message, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException("Payment service is unavailable or rejected the refund.", null, response.StatusCode);
        }

        return (await response.Content.ReadFromJsonAsync<RefundSession>(cancellationToken: cancellationToken))
            ?? throw new HttpRequestException("Payment service returned an empty refund response.");
    }

    private HttpRequestMessage CreateSignedRequest(HttpMethod method, string pathAndQuery, byte[] body)
    {
        var secret = configuration["ServiceAuth:PaymentServiceKey"]
            ?? throw new InvalidOperationException("ServiceAuth:PaymentServiceKey is required.");
        var message = new HttpRequestMessage(method, pathAndQuery);
        if (body.Length > 0) message.Content = new ByteArrayContent(body);
        if (body.Length > 0) message.Content!.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        message.Headers.Add("X-Service-Timestamp", timestamp.ToString(System.Globalization.CultureInfo.InvariantCulture));
        message.Headers.Add("X-Service-Signature", ServiceRequestSignature.Create(method.Method, pathAndQuery, timestamp, body, secret));
        return message;
    }
}