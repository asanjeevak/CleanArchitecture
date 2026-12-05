using System.Security.Cryptography;
using System.Text;
using Microservices.PaymentService;
using Xunit;

namespace Microservices.Tests;

public sealed class WebhookSignatureVerifierTests
{
    [Fact]
    public void Stripe_signature_requires_the_raw_body_and_recent_timestamp()
    {
        const string secret = "whsec_test_secret";
        var body = Encoding.UTF8.GetBytes("{\"id\":\"evt_123\",\"type\":\"checkout.session.completed\"}");
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var payload = Encoding.UTF8.GetBytes($"{timestamp}.{Encoding.UTF8.GetString(body)}");
        var signature = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), payload));

        Assert.True(WebhookSignatureVerifier.VerifyStripe(body, $"t={timestamp},v1={signature}", secret));
        Assert.False(WebhookSignatureVerifier.VerifyStripe(Encoding.UTF8.GetBytes("{}"), $"t={timestamp},v1={signature}", secret));
        Assert.False(WebhookSignatureVerifier.VerifyStripe(body, $"t={timestamp - 600},v1={signature}", secret));
    }

    [Fact]
    public void Razorpay_signature_is_bound_to_the_raw_request_body()
    {
        const string secret = "razorpay_test_webhook_secret";
        var body = Encoding.UTF8.GetBytes("{\"event\":\"payment_link.paid\"}");
        var signature = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body));

        Assert.True(WebhookSignatureVerifier.VerifyRazorpay(body, signature, secret));
        Assert.False(WebhookSignatureVerifier.VerifyRazorpay(Encoding.UTF8.GetBytes("{\"event\":\"payment.failed\"}"), signature, secret));
    }
}