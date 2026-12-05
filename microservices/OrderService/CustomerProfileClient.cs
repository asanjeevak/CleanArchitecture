using System.Net;
using System.Net.Http.Json;
using Microservices.Contracts;

namespace Microservices.OrderService;

public sealed class CustomerProfileClient(HttpClient httpClient, IConfiguration configuration)
{
    public async Task<CustomerProfile?> GetAsync(Guid customerId, CancellationToken cancellationToken)
    {
        var uri = new Uri(httpClient.BaseAddress!, $"internal/customers/{customerId}");
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var secret = configuration["ServiceAuth:CustomerServiceKey"]
            ?? throw new InvalidOperationException("ServiceAuth:CustomerServiceKey is required.");
        request.Headers.Add("X-Service-Timestamp", timestamp.ToString(System.Globalization.CultureInfo.InvariantCulture));
        request.Headers.Add("X-Service-Signature", ServiceRequestSignature.Create(
            request.Method.Method, uri.PathAndQuery, timestamp, ReadOnlySpan<byte>.Empty, secret));

        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<CustomerProfile>(cancellationToken: cancellationToken);
    }
}