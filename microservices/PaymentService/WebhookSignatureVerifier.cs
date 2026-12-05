using System.Security.Cryptography;
using System.Text;

namespace Microservices.PaymentService;

public static class WebhookSignatureVerifier
{
    public static bool VerifyStripe(ReadOnlySpan<byte> rawBody, string signatureHeader, string secret)
    {
        long? timestamp = null;
        var signatures = new List<string>();
        foreach (var component in signatureHeader.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var pair = component.Split('=', 2);
            if (pair.Length != 2) continue;
            if (pair[0] == "t" && long.TryParse(pair[1], out var parsedTimestamp)) timestamp = parsedTimestamp;
            if (pair[0] == "v1") signatures.Add(pair[1]);
        }

        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (timestamp is null || timestamp < now - 300 || timestamp > now + 300) return false;
        var signedPayload = Encoding.UTF8.GetBytes($"{timestamp.Value}.{Encoding.UTF8.GetString(rawBody)}");
        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), signedPayload);
        return signatures.Any(signature => FixedTimeHexMatch(expected, signature));
    }

    public static bool VerifyRazorpay(ReadOnlySpan<byte> rawBody, string signatureHeader, string secret)
    {
        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), rawBody);
        return FixedTimeHexMatch(expected, signatureHeader);
    }

    private static bool FixedTimeHexMatch(ReadOnlySpan<byte> expected, string suppliedHex)
    {
        try
        {
            var supplied = Convert.FromHexString(suppliedHex);
            return supplied.Length == expected.Length && CryptographicOperations.FixedTimeEquals(expected, supplied);
        }
        catch (FormatException)
        {
            return false;
        }
    }
}