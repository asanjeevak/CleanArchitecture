using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microservices.Contracts;

namespace Microservices.PaymentService;

public sealed record GatewayCheckout(string Reference, string CheckoutUrl);
public sealed record GatewayRefund(string Reference, string Status);

public sealed class PaymentGatewayClient(IHttpClientFactory clients, IConfiguration configuration, IHostEnvironment environment)
{
    public async Task<GatewayCheckout> CreateCheckoutAsync(
        PaymentAttemptRecord payment,
        CreatePaymentRequest request,
        CancellationToken cancellationToken)
    {
        if (request.Method == "Upi" && request.CurrencyCode != "INR")
        {
            throw new InvalidOperationException("UPI checkout requires INR currency.");
        }

        return request.Gateway switch
        {
            "Demo" => CreateDemo(payment),
            "Stripe" => await CreateStripeAsync(payment, request, cancellationToken),
            "Razorpay" => await CreateRazorpayAsync(payment, request, cancellationToken),
            _ => throw new InvalidOperationException("Select Stripe, Razorpay, or Demo checkout.")
        };
    }

    public async Task<GatewayRefund> CreateRefundAsync(
        PaymentAttemptRecord payment,
        PaymentRefundRecord refund,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        if (payment.Gateway == "Demo" &&
            (!configuration.GetValue<bool>("Payments:EnableDemo") || !environment.IsDevelopment()))
        {
            throw new InvalidOperationException("The demo gateway is only available in Development.");
        }

        return payment.Gateway switch
        {
            "Demo" => new GatewayRefund($"demo-refund-{refund.Id:N}", "processed"),
            "Stripe" => await CreateStripeRefundAsync(payment, refund, idempotencyKey, cancellationToken),
            "Razorpay" => await CreateRazorpayRefundAsync(payment, refund, cancellationToken),
            _ => throw new InvalidOperationException("Unsupported payment gateway.")
        };
    }

    private GatewayCheckout CreateDemo(PaymentAttemptRecord payment)
    {
        if (!configuration.GetValue<bool>("Payments:EnableDemo") || !environment.IsDevelopment())
        {
            throw new InvalidOperationException("The demo gateway is only available in Development.");
        }

        var baseUrl = configuration["Payments:DemoBaseUrl"] ?? "http://localhost:5090";
        return new GatewayCheckout($"demo-{payment.Id:N}", $"{baseUrl.TrimEnd('/')}/demo/payments/{payment.Id}");
    }

    private async Task<GatewayCheckout> CreateStripeAsync(
        PaymentAttemptRecord payment,
        CreatePaymentRequest request,
        CancellationToken cancellationToken)
    {
        var secret = configuration["Payments:Stripe:SecretKey"];
        if (string.IsNullOrWhiteSpace(secret)) throw new InvalidOperationException("Stripe credentials are not configured.");
        if (request.Method == "Upi" && !configuration.GetValue<bool>("Payments:Stripe:EnableUpi"))
        {
            throw new InvalidOperationException("Stripe UPI is not enabled for this merchant account.");
        }

        var fields = new List<KeyValuePair<string, string>>
        {
            new("mode", "payment"),
            new("success_url", ReturnUrl(request.SuccessUrl, payment)),
            new("cancel_url", ReturnUrl(request.CancelUrl, payment)),
            new("client_reference_id", payment.Id.ToString("N")),
            new("metadata[payment_id]", payment.Id.ToString("N")),
            new("metadata[order_id]", payment.OrderId.ToString("N")),
            new("line_items[0][price_data][currency]", request.CurrencyCode.ToLowerInvariant()),
            new("line_items[0][price_data][unit_amount]", request.AmountMinor.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new("line_items[0][price_data][product_data][name]", $"Order {payment.OrderId:N}"),
            new("line_items[0][quantity]", "1"),
            new("payment_method_types[0]", request.Method == "Upi" ? "upi" : "card")
        };

        using var message = new HttpRequestMessage(HttpMethod.Post, "v1/checkout/sessions")
        {
            Content = new FormUrlEncodedContent(fields)
        };
        message.Headers.Authorization = new AuthenticationHeaderValue(
            "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{secret}:")));
        message.Headers.Add("Idempotency-Key", request.IdempotencyKey);

        using var response = await clients.CreateClient("stripe").SendAsync(message, cancellationToken);
        if ((int)response.StatusCode >= 500) throw new HttpRequestException("Stripe returned a server error.");
        if (!response.IsSuccessStatusCode)
        {
            throw new GatewayRejectedException("Stripe rejected checkout creation.");
        }

        using var body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
        return new GatewayCheckout(body.RootElement.GetProperty("id").GetString()!, body.RootElement.GetProperty("url").GetString()!);
    }

    private async Task<GatewayRefund> CreateStripeRefundAsync(
        PaymentAttemptRecord payment,
        PaymentRefundRecord refund,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        var secret = configuration["Payments:Stripe:SecretKey"];
        if (string.IsNullOrWhiteSpace(secret) || string.IsNullOrWhiteSpace(payment.GatewayPaymentReference))
            throw new InvalidOperationException("Stripe payment reference or credentials are missing for the refund.");

        using var message = new HttpRequestMessage(HttpMethod.Post, "v1/refunds")
        {
            Content = new FormUrlEncodedContent(
            [
                new("payment_intent", payment.GatewayPaymentReference),
                new("metadata[refund_id]", refund.Id.ToString("N"))
            ])
        };
        message.Headers.Authorization = new AuthenticationHeaderValue(
            "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{secret}:")));
        message.Headers.Add("Idempotency-Key", idempotencyKey);

        using var response = await clients.CreateClient("stripe").SendAsync(message, cancellationToken);
        if ((int)response.StatusCode >= 500) throw new HttpRequestException("Stripe returned a server error.");
        if (!response.IsSuccessStatusCode) throw new GatewayRejectedException("Stripe rejected the refund.");

        using var body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
        return new GatewayRefund(body.RootElement.GetProperty("id").GetString()!,
            body.RootElement.GetProperty("status").GetString() ?? "pending");
    }

    private async Task<GatewayRefund> CreateRazorpayRefundAsync(
        PaymentAttemptRecord payment,
        PaymentRefundRecord refund,
        CancellationToken cancellationToken)
    {
        var keyId = configuration["Payments:Razorpay:KeyId"];
        var keySecret = configuration["Payments:Razorpay:KeySecret"];
        if (string.IsNullOrWhiteSpace(keyId) || string.IsNullOrWhiteSpace(keySecret) ||
            string.IsNullOrWhiteSpace(payment.GatewayPaymentReference))
            throw new InvalidOperationException("Razorpay payment reference or credentials are missing for the refund.");

        using var message = new HttpRequestMessage(HttpMethod.Post,
            $"v1/payments/{Uri.EscapeDataString(payment.GatewayPaymentReference)}/refund")
        {
            Content = JsonContent.Create(new
            {
                amount = refund.AmountMinor,
                notes = new { refund_id = refund.Id.ToString("N"), order_id = payment.OrderId.ToString("N") }
            })
        };
        message.Headers.Authorization = new AuthenticationHeaderValue(
            "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{keyId}:{keySecret}")));

        using var response = await clients.CreateClient("razorpay").SendAsync(message, cancellationToken);
        if ((int)response.StatusCode >= 500) throw new HttpRequestException("Razorpay returned a server error.");
        if (!response.IsSuccessStatusCode) throw new GatewayRejectedException("Razorpay rejected the refund.");

        using var body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
        return new GatewayRefund(body.RootElement.GetProperty("id").GetString()!,
            body.RootElement.GetProperty("status").GetString() ?? "pending");
    }

    private async Task<GatewayCheckout> CreateRazorpayAsync(
        PaymentAttemptRecord payment,
        CreatePaymentRequest request,
        CancellationToken cancellationToken)
    {
        var keyId = configuration["Payments:Razorpay:KeyId"];
        var keySecret = configuration["Payments:Razorpay:KeySecret"];
        if (string.IsNullOrWhiteSpace(keyId) || string.IsNullOrWhiteSpace(keySecret))
        {
            throw new InvalidOperationException("Razorpay credentials are not configured.");
        }

        var payload = new Dictionary<string, object>
        {
            ["amount"] = request.AmountMinor,
            ["currency"] = request.CurrencyCode,
            ["reference_id"] = payment.Id.ToString("N"),
            ["description"] = $"Order {payment.OrderId:N}",
            ["callback_url"] = ReturnUrl(request.SuccessUrl, payment),
            ["callback_method"] = "get",
            ["accept_partial"] = false,
            ["reminder_enable"] = false,
            ["notes"] = new Dictionary<string, string>
            {
                ["payment_id"] = payment.Id.ToString("N"),
                ["order_id"] = payment.OrderId.ToString("N")
            }
        };
        if (request.Method == "Upi") payload["upi_link"] = true;

        using var message = new HttpRequestMessage(HttpMethod.Post, "v1/payment_links")
        {
            Content = JsonContent.Create(payload)
        };
        message.Headers.Authorization = new AuthenticationHeaderValue(
            "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{keyId}:{keySecret}")));

        using var response = await clients.CreateClient("razorpay").SendAsync(message, cancellationToken);
        if ((int)response.StatusCode >= 500) throw new HttpRequestException("Razorpay returned a server error.");
        if (!response.IsSuccessStatusCode)
        {
            throw new GatewayRejectedException("Razorpay rejected payment-link creation.");
        }

        using var body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
        return new GatewayCheckout(body.RootElement.GetProperty("id").GetString()!, body.RootElement.GetProperty("short_url").GetString()!);
    }

    private static string ReturnUrl(string value, PaymentAttemptRecord payment) =>
        value.Replace("{orderId}", payment.OrderId.ToString("N"), StringComparison.Ordinal)
            .Replace("{paymentId}", payment.Id.ToString("N"), StringComparison.Ordinal);
}

public sealed class GatewayRejectedException(string message) : Exception(message);