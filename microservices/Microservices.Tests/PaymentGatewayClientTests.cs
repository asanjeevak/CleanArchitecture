using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microservices.Contracts;
using Microservices.PaymentService;
using Xunit;

namespace Microservices.Tests;

public sealed class PaymentGatewayClientTests
{
    [Fact]
    public async Task Stripe_checkout_uses_provider_idempotency_and_hosted_redirect()
    {
        var handler = new FakeGatewayHandler("{\"id\":\"cs_test_1\",\"url\":\"https://checkout.stripe.test/session\"}");
        var client = CreateClient(new Dictionary<string, string?>
        {
            ["Payments:Stripe:SecretKey"] = "sk_test_fake_only",
            ["Payments:Stripe:EnableUpi"] = "true",
            ["Payments:AllowedReturnOrigins"] = "https://store.example.test"
        }, handler);
        var payment = NewPayment();
        var request = new CreatePaymentRequest(payment.OrderId, "order-key-001", 1299, "INR", "Stripe", "Upi",
            "https://store.example.test/payment-return", "https://store.example.test/payment-cancel");

        var session = await client.CreateCheckoutAsync(payment, request, CancellationToken.None);

        Assert.Equal("cs_test_1", session.Reference);
        Assert.Equal("https://checkout.stripe.test/session", session.CheckoutUrl);
        Assert.Equal("order-key-001", handler.LastRequest!.Headers.GetValues("Idempotency-Key").Single());
        Assert.Equal("upi", handler.LastForm!["payment_method_types[0]"]);
        Assert.Equal("1299", handler.LastForm["line_items[0][price_data][unit_amount]"]);
    }

    [Fact]
    public async Task Upi_rejects_non_inr_before_any_gateway_call()
    {
        var handler = new FakeGatewayHandler("{}");
        var client = CreateClient(new Dictionary<string, string?>
        {
            ["Payments:Stripe:SecretKey"] = "sk_test_fake_only",
            ["Payments:AllowedReturnOrigins"] = "https://store.example.test"
        }, handler);
        var request = new CreatePaymentRequest(Guid.NewGuid(), "order-key-002", 1299, "USD", "Stripe", "Upi",
            "https://store.example.test/return", "https://store.example.test/cancel");

        await Assert.ThrowsAsync<InvalidOperationException>(() => client.CreateCheckoutAsync(NewPayment(), request, CancellationToken.None));

        Assert.Null(handler.LastRequest);
    }

    [Fact]
    public async Task Demo_gateway_is_only_available_in_development()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Payments:EnableDemo"] = "true",
            ["Payments:DemoBaseUrl"] = "http://localhost:8083"
        }).Build();
        var client = new PaymentGatewayClient(new FakeHttpClientFactory(new FakeGatewayHandler("{}")), configuration,
            new TestHostEnvironment("Production"));
        var request = new CreatePaymentRequest(Guid.NewGuid(), "order-key-003", 1299, "INR", "Demo", "Upi",
            "http://localhost:8082/return", "http://localhost:8082/cancel");

        await Assert.ThrowsAsync<InvalidOperationException>(() => client.CreateCheckoutAsync(NewPayment(), request, CancellationToken.None));
    }

    [Fact]
    public async Task Stripe_refund_is_full_amount_and_idempotent()
    {
        var handler = new FakeGatewayHandler("{\"id\":\"re_test_1\",\"status\":\"succeeded\"}");
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Payments:Stripe:SecretKey"] = "sk_test_fake_only"
        }).Build();
        var client = new PaymentGatewayClient(new FakeHttpClientFactory(handler), configuration, new TestHostEnvironment("Development"));
        var payment = NewPayment();
        payment.GatewayPaymentReference = "pi_test_1";
        var refund = new PaymentRefundRecord { Id = Guid.NewGuid(), PaymentId = payment.Id, AmountMinor = payment.AmountMinor };

        var result = await client.CreateRefundAsync(payment, refund, "refund-key-001", CancellationToken.None);

        Assert.Equal("re_test_1", result.Reference);
        Assert.Equal("refund-key-001", handler.LastRequest!.Headers.GetValues("Idempotency-Key").Single());
        Assert.Equal("pi_test_1", handler.LastForm!["payment_intent"]);
    }

    private static PaymentAttemptRecord NewPayment() => new()
    {
        Id = Guid.NewGuid(),
        OrderId = Guid.NewGuid(),
        AmountMinor = 1299,
        CurrencyCode = "INR",
        Gateway = "Stripe",
        Method = "Upi"
    };

    private static PaymentGatewayClient CreateClient(
        Dictionary<string, string?> settings,
        FakeGatewayHandler handler)
    {
        settings["Payments:AllowedReturnOrigins"] = "https://store.example.test";
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        return new PaymentGatewayClient(new FakeHttpClientFactory(handler), configuration, new TestHostEnvironment("Development"));
    }

    private sealed class FakeGatewayHandler(string responseBody) : HttpMessageHandler
    {
        public HttpRequestMessage? LastRequest { get; private set; }
        public Dictionary<string, string>? LastForm { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            if (request.Content is FormUrlEncodedContent)
            {
                var values = System.Web.HttpUtility.ParseQueryString(await request.Content.ReadAsStringAsync(cancellationToken));
                LastForm = values.AllKeys.Where(key => key is not null).ToDictionary(key => key!, key => values[key]!);
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(responseBody) };
        }
    }

    private sealed class FakeHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false)
        {
            BaseAddress = new Uri(name == "stripe" ? "https://api.stripe.test/" : "https://api.razorpay.test/")
        };
    }

    private sealed class TestHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "Microservices.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}