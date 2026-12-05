using System.Text;
using Microservices.Contracts;
using Xunit;

namespace Microservices.Tests;

public sealed class ServiceRequestSignatureTests
{
    [Fact]
    public void Signature_verifies_only_for_matching_method_path_timestamp_body_and_key()
    {
        const string key = "test-only-key-with-at-least-thirty-two-characters";
        const string path = "/internal/catalog/products/abc123?view=quote";
        var body = Encoding.UTF8.GetBytes("{\"productId\":\"abc123\"}");
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var signature = ServiceRequestSignature.Create("GET", path, timestamp, body, key);

        Assert.True(ServiceRequestSignature.Verify("GET", path, timestamp, body, signature, key));
        Assert.False(ServiceRequestSignature.Verify("POST", path, timestamp, body, signature, key));
        Assert.False(ServiceRequestSignature.Verify("GET", path, timestamp, Encoding.UTF8.GetBytes("{}"), signature, key));
        Assert.False(ServiceRequestSignature.Verify("GET", path, timestamp - 600, body, signature, key));
    }
}