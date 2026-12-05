using System.Security.Cryptography;
using System.Text.Json;
using Microservices.PaymentService;
using Microservices.Contracts;
using Microsoft.EntityFrameworkCore;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);
var connectionString = builder.Configuration.GetConnectionString("Payments") ?? builder.Configuration["Payments:ConnectionString"];
var serviceSecret = builder.Configuration["ServiceAuth:OrderServiceKey"];
if (string.IsNullOrWhiteSpace(connectionString) || string.IsNullOrWhiteSpace(serviceSecret) || serviceSecret.Length < 32)
{
    throw new InvalidOperationException("Payment database and a 32-character Order-service signing key are required.");
}

builder.Services.AddDbContext<PaymentDbContext>(options => options.UseNpgsql(connectionString));
builder.Services.AddHttpClient("stripe", client =>
{
    client.BaseAddress = new Uri("https://api.stripe.com/");
    client.Timeout = TimeSpan.FromSeconds(15);
});
builder.Services.AddHttpClient("razorpay", client =>
{
    client.BaseAddress = new Uri("https://api.razorpay.com/");
    client.Timeout = TimeSpan.FromSeconds(15);
});
builder.Services.AddSingleton<PaymentGatewayClient>();
builder.Services.AddHostedService<PaymentOutboxPublisher>();
builder.Services.AddProblemDetails();
builder.Services.AddHealthChecks();
builder.Services.AddOpenApi();
builder.Logging.AddJsonConsole();

var app = builder.Build();
if (app.Environment.IsDevelopment() && builder.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<PaymentDbContext>().Database.MigrateAsync();
}
app.UseExceptionHandler();
app.Use(async (context, next) =>
{
    if (!context.Request.Path.StartsWithSegments("/internal"))
    {
        await next();
        return;
    }

    var secret = app.Configuration["ServiceAuth:OrderServiceKey"];
    if (string.IsNullOrWhiteSpace(secret))
    {
        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        return;
    }

    var rawBody = await ReadBodyAsync(context.Request, context.RequestAborted);
    if (rawBody is null)
    {
        context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
        return;
    }

    if (!long.TryParse(context.Request.Headers["X-Service-Timestamp"], out var timestamp) ||
        !context.Request.Headers.TryGetValue("X-Service-Signature", out var signature) ||
        !ServiceRequestSignature.Verify(context.Request.Method,
            context.Request.Path.ToUriComponent() + context.Request.QueryString.ToUriComponent(), timestamp,
            rawBody, signature.ToString(), secret))
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }

    await next();
});
if (app.Environment.IsDevelopment()) app.MapOpenApi();

app.MapGet("/health/live", () => Results.Ok(new { status = "Healthy" })).AllowAnonymous();
app.MapGet("/health/ready", async (PaymentDbContext db, CancellationToken cancellationToken) =>
{
    await db.Database.CanConnectAsync(cancellationToken);
    return Results.Ok(new { status = "Healthy" });
}).AllowAnonymous();

var internalGroup = app.MapGroup("/internal").AllowAnonymous();

internalGroup.MapPost("/payments", async (CreatePaymentRequest request, PaymentDbContext db,
    PaymentGatewayClient gateways, CancellationToken cancellationToken) =>
{
    var validation = ValidateRequest(request, app.Configuration);
    if (validation is not null)
    {
        return (IResult)Results.Problem(validation, statusCode: StatusCodes.Status400BadRequest);
    }

    var requestHash = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(request)));
    var existing = await db.Payments.AsNoTracking()
        .SingleOrDefaultAsync(payment => payment.IdempotencyKey == request.IdempotencyKey, cancellationToken);
    if (existing is not null)
    {
        if (existing.RequestHash != requestHash)
        {
            return Results.Conflict(new { title = "Idempotency conflict", detail = "This key was already used with a different payment request." });
        }

        return existing.CheckoutUrl is null
            ? Results.Accepted($"/internal/payments/{existing.Id}", ToSession(existing, "PendingReconciliation"))
            : Results.Ok(ToSession(existing));
    }

    var payment = new PaymentAttemptRecord
    {
        OrderId = request.OrderId,
        IdempotencyKey = request.IdempotencyKey,
        RequestHash = requestHash,
        AmountMinor = request.AmountMinor,
        CurrencyCode = request.CurrencyCode,
        Gateway = request.Gateway,
        Method = request.Method,
        Status = "Creating",
        RecipientEmail = request.RecipientEmail,
        RecipientPhone = request.RecipientPhone,
        EmailConsented = request.EmailNotificationsConsented,
        SmsConsented = request.SmsNotificationsConsented
    };
    db.Payments.Add(payment);
    try
    {
        await db.SaveChangesAsync(cancellationToken);
    }
    catch (DbUpdateException)
    {
        var concurrent = await db.Payments.AsNoTracking()
            .SingleOrDefaultAsync(item => item.IdempotencyKey == request.IdempotencyKey, cancellationToken);
        if (concurrent is null) throw;
        return concurrent.RequestHash == requestHash
            ? Results.Ok(ToSession(concurrent, "PendingReconciliation"))
            : Results.Conflict(new { title = "Idempotency conflict" });
    }

    GatewayCheckout checkout;
    try
    {
        checkout = await gateways.CreateCheckoutAsync(payment, request, cancellationToken);
    }
    catch (GatewayRejectedException)
    {
        payment.Status = "Failed";
        payment.UpdatedUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        return Results.Problem("The payment provider rejected checkout creation.", statusCode: StatusCodes.Status502BadGateway);
    }
    catch (HttpRequestException)
    {
        payment.Status = "PendingReconciliation";
        payment.UpdatedUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        return Results.Accepted($"/internal/payments/{payment.Id}", ToSession(payment));
    }
    catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
    {
        payment.Status = "PendingReconciliation";
        payment.UpdatedUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        return Results.Accepted($"/internal/payments/{payment.Id}", ToSession(payment));
    }

    payment.GatewayReference = checkout.Reference;
    payment.CheckoutUrl = checkout.CheckoutUrl;
    payment.Status = "RequiresAction";
    payment.UpdatedUtc = DateTimeOffset.UtcNow;
    await db.SaveChangesAsync(cancellationToken);
    return Results.Created($"/internal/payments/{payment.Id}", ToSession(payment));
});

internalGroup.MapGet("/payments/by-order/{orderId:guid}", async (Guid orderId, PaymentDbContext db, CancellationToken cancellationToken) =>
{
    var payment = await db.Payments.AsNoTracking().Where(item => item.OrderId == orderId)
        .OrderByDescending(item => item.CreatedUtc).FirstOrDefaultAsync(cancellationToken);
    return payment is null ? (IResult)Results.NotFound() : Results.Ok(ToSession(payment));
});

internalGroup.MapPost("/payments/{paymentId:guid}/refund", async (Guid paymentId, CreateRefundRequest request,
    PaymentDbContext db, PaymentGatewayClient gateways, CancellationToken cancellationToken) =>
{
    if (string.IsNullOrWhiteSpace(request.IdempotencyKey) || request.IdempotencyKey.Length is < 8 or > 128)
    {
        return (IResult)Results.Problem("Provide an 8–128 character refund idempotency key.", statusCode: StatusCodes.Status400BadRequest);
    }

    var payment = await db.Payments.SingleOrDefaultAsync(item => item.Id == paymentId, cancellationToken);
    if (payment is null) return Results.NotFound();
    var idempotencyKey = $"refund:{payment.Id:N}:{request.IdempotencyKey}";
    var requestHash = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { payment.Id, payment.AmountMinor })));
    var priorRefund = await db.Refunds.AsNoTracking()
        .SingleOrDefaultAsync(item => item.IdempotencyKey == idempotencyKey, cancellationToken);
    if (priorRefund is not null)
    {
        if (priorRefund.RequestHash != requestHash)
            return Results.Conflict(new { title = "Idempotency conflict", detail = "This key was already used for a different refund." });
        return Results.Ok(ToRefundSession(priorRefund));
    }
    if (payment.Status != "Captured")
        return Results.Conflict(new { title = "Payment is not refundable", detail = "Only a captured payment can be refunded." });
    if (string.IsNullOrWhiteSpace(payment.GatewayPaymentReference))
        return Results.Conflict(new { title = "Payment reference unavailable", detail = "Reconcile the gateway payment before requesting a refund." });

    var refund = new PaymentRefundRecord
    {
        PaymentId = payment.Id,
        IdempotencyKey = idempotencyKey,
        RequestHash = requestHash,
        AmountMinor = payment.AmountMinor,
        CurrencyCode = payment.CurrencyCode
    };
    db.Refunds.Add(refund);
    await db.SaveChangesAsync(cancellationToken);

    GatewayRefund gatewayRefund;
    try
    {
        gatewayRefund = await gateways.CreateRefundAsync(payment, refund, idempotencyKey, cancellationToken);
    }
    catch (GatewayRejectedException)
    {
        refund.Status = "Failed";
        refund.UpdatedUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        return Results.Problem("The payment provider rejected the refund.", statusCode: StatusCodes.Status502BadGateway);
    }
    catch (HttpRequestException)
    {
        refund.Status = "PendingReconciliation";
        refund.UpdatedUtc = DateTimeOffset.UtcNow;
        await AddPaymentStateEventAsync(db, payment, "RefundPending", cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return Results.Accepted($"/internal/refunds/{refund.Id}", ToRefundSession(refund));
    }
    catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
    {
        refund.Status = "PendingReconciliation";
        refund.UpdatedUtc = DateTimeOffset.UtcNow;
        await AddPaymentStateEventAsync(db, payment, "RefundPending", cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return Results.Accepted($"/internal/refunds/{refund.Id}", ToRefundSession(refund));
    }

    refund.GatewayRefundReference = gatewayRefund.Reference;
    refund.Status = payment.Gateway == "Demo" ? "Refunded" : "RefundPending";
    refund.UpdatedUtc = DateTimeOffset.UtcNow;
    await AddPaymentStateEventAsync(db, payment, refund.Status, cancellationToken);
    await db.SaveChangesAsync(cancellationToken);
    return Results.Created($"/internal/refunds/{refund.Id}", ToRefundSession(refund));
});

internalGroup.MapGet("/refunds/{refundId:guid}", async (Guid refundId, PaymentDbContext db, CancellationToken cancellationToken) =>
{
    var refund = await db.Refunds.AsNoTracking().SingleOrDefaultAsync(item => item.Id == refundId, cancellationToken);
    return refund is null ? (IResult)Results.NotFound() : Results.Ok(ToRefundSession(refund));
});

app.MapPost("/webhooks/stripe", async (HttpRequest request, PaymentDbContext db, CancellationToken cancellationToken) =>
{
    var secret = app.Configuration["Payments:Stripe:WebhookSecret"];
    if (string.IsNullOrWhiteSpace(secret)) return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
    var rawBody = await ReadBodyAsync(request, cancellationToken);
    if (rawBody is null) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
    var signature = request.Headers["Stripe-Signature"].ToString();
    if (!WebhookSignatureVerifier.VerifyStripe(rawBody, signature, secret)) return Results.Unauthorized();
    using var json = JsonDocument.Parse(rawBody);
    var root = json.RootElement;
    var eventId = root.GetProperty("id").GetString();
    var eventType = root.GetProperty("type").GetString() ?? "unknown";
    var obj = root.GetProperty("data").GetProperty("object");
    var paymentIdText = obj.TryGetProperty("metadata", out var metadata) && metadata.TryGetProperty("payment_id", out var paymentValue)
        ? paymentValue.GetString()
        : obj.TryGetProperty("client_reference_id", out var clientReference) ? clientReference.GetString() : null;
    var providerReference = obj.TryGetProperty("id", out var providerId) ? providerId.GetString() : null;
    var paymentIntent = GetString(obj, "payment_intent");
    var amountMinor = GetLong(obj, "amount_total");
    var currencyCode = GetString(obj, "currency")?.ToUpperInvariant();
    var newStatus = eventType switch
    {
        "checkout.session.completed" when obj.TryGetProperty("payment_status", out var paid) && paid.GetString() == "paid" => "Captured",
        "checkout.session.async_payment_succeeded" => "Captured",
        "checkout.session.async_payment_failed" => "Failed",
        "refund.updated" when GetString(obj, "status") == "succeeded" => "Refunded",
        "refund.updated" when GetString(obj, "status") == "failed" => "Captured",
        "charge.dispute.created" => "Disputed",
        _ => null
    };
    var result = await ApplyWebhookAsync(db, "Stripe", eventId, eventType, rawBody, paymentIdText,
        providerReference, paymentIntent, amountMinor, currencyCode, newStatus, cancellationToken);
    return Results.Ok(result);
}).AllowAnonymous();

app.MapPost("/webhooks/razorpay", async (HttpRequest request, PaymentDbContext db, CancellationToken cancellationToken) =>
{
    var secret = app.Configuration["Payments:Razorpay:WebhookSecret"];
    if (string.IsNullOrWhiteSpace(secret)) return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
    var rawBody = await ReadBodyAsync(request, cancellationToken);
    if (rawBody is null) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
    var signature = request.Headers["X-Razorpay-Signature"].ToString();
    if (!WebhookSignatureVerifier.VerifyRazorpay(rawBody, signature, secret)) return Results.Unauthorized();
    using var json = JsonDocument.Parse(rawBody);
    var root = json.RootElement;
    var eventId = request.Headers["X-Razorpay-Event-Id"].ToString();
    var eventType = root.TryGetProperty("event", out var eventElement) ? eventElement.GetString() ?? "unknown" : "unknown";
    var entity = GetRazorpayEntity(root, eventType);
    var paymentIdText = GetString(entity, "reference_id") ?? GetNestedString(entity, "notes", "payment_id");
    var providerReference = GetString(entity, "id");
    var providerPaymentId = GetString(entity, "payment_id") ?? GetNestedString(root, "payload", "payment", "entity", "id");
    var amountMinor = GetLong(entity, "amount");
    var currencyCode = GetString(entity, "currency")?.ToUpperInvariant();
    var newStatus = eventType switch
    {
        "payment_link.paid" or "payment.captured" => "Captured",
        "payment.failed" or "payment_link.expired" => "Failed",
        "refund.processed" => "Refunded",
        "refund.failed" => "Captured",
        "payment.dispute.created" => "Disputed",
        _ => null
    };
    var result = await ApplyWebhookAsync(db, "Razorpay", eventId, eventType, rawBody, paymentIdText,
        providerReference, providerPaymentId, amountMinor, currencyCode, newStatus, cancellationToken);
    return Results.Ok(result);
}).AllowAnonymous();

if (app.Environment.IsDevelopment() && app.Configuration.GetValue<bool>("Payments:EnableDemo"))
{
    app.MapGet("/demo/payments/{paymentId:guid}", async (Guid paymentId, PaymentDbContext db, CancellationToken cancellationToken) =>
    {
        var payment = await db.Payments.AsNoTracking().SingleOrDefaultAsync(item => item.Id == paymentId, cancellationToken);
        if (payment is null) return Results.NotFound();
        var html = $"<main><h1>Local payment demo</h1><p>Order {payment.OrderId:N}: {payment.AmountMinor} {payment.CurrencyCode}</p>" +
                   $"<form method='post' action='/demo/payments/{payment.Id}/complete'><button>Simulate payment success</button></form></main>";
        return Results.Content(html, "text/html");
    }).AllowAnonymous();

    app.MapPost("/demo/payments/{paymentId:guid}/complete", async (Guid paymentId, PaymentDbContext db, CancellationToken cancellationToken) =>
    {
        var payment = await db.Payments.SingleOrDefaultAsync(item => item.Id == paymentId, cancellationToken);
        if (payment is null) return Results.NotFound();
        payment.GatewayPaymentReference ??= $"demo-payment-{payment.Id:N}";
        await AddPaymentStateEventAsync(db, payment, "Captured", cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return Results.Redirect($"/demo/payments/{payment.Id}");
    }).AllowAnonymous();
}

app.Run();

static string? ValidateRequest(CreatePaymentRequest request, IConfiguration configuration)
{
    if (request.OrderId == Guid.Empty || request.AmountMinor <= 0 || string.IsNullOrWhiteSpace(request.IdempotencyKey) ||
        request.IdempotencyKey.Length is < 8 or > 128)
        return "Order ID, positive amount, and an 8–128 character idempotency key are required.";
    if (request.CurrencyCode is not ("USD" or "INR")) return "This sample currently supports USD and INR minor units only.";
    if (request.Method is not ("Card" or "Upi")) return "Method must be Card or Upi.";
    if (request.Gateway is not ("Stripe" or "Razorpay" or "Demo")) return "Gateway must be Stripe, Razorpay, or Demo.";
    if (request.Method == "Upi" && request.CurrencyCode != "INR") return "UPI checkout requires INR currency.";
    var allowedOrigins = (configuration["Payments:AllowedReturnOrigins"] ?? "")
        .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    if (!Uri.TryCreate(request.SuccessUrl, UriKind.Absolute, out var success) ||
        !Uri.TryCreate(request.CancelUrl, UriKind.Absolute, out var cancel) ||
        !allowedOrigins.Contains(success.GetLeftPart(UriPartial.Authority), StringComparer.OrdinalIgnoreCase) ||
        !allowedOrigins.Contains(cancel.GetLeftPart(UriPartial.Authority), StringComparer.OrdinalIgnoreCase))
        return "Return URLs must use an approved application origin.";
    if (request.RecipientEmail?.Length > 254 || request.RecipientPhone?.Length > 32) return "Notification contact is too long.";
    return null;
}

static PaymentSession ToSession(PaymentAttemptRecord payment, string? statusOverride = null) =>
    new(payment.Id, payment.OrderId, statusOverride ?? payment.Status, payment.Gateway, payment.CheckoutUrl,
        payment.CurrencyCode, payment.AmountMinor);

static RefundSession ToRefundSession(PaymentRefundRecord refund) =>
    new(refund.Id, refund.PaymentId, refund.Status, refund.AmountMinor, refund.CurrencyCode, refund.GatewayRefundReference);

static async Task<byte[]?> ReadBodyAsync(HttpRequest request, CancellationToken cancellationToken)
{
    if (request.ContentLength is > 1_048_576) return null;
    request.EnableBuffering(bufferThreshold: 65_536, bufferLimit: 1_048_576);
    try
    {
        await using var memory = new MemoryStream();
        await request.Body.CopyToAsync(memory, cancellationToken);
        request.Body.Position = 0;
        return memory.Length > 1_048_576 ? null : memory.ToArray();
    }
    catch (IOException)
    {
        return null;
    }
}

static JsonElement GetRazorpayEntity(JsonElement root, string eventType)
{
    var type = eventType.StartsWith("payment_link.", StringComparison.Ordinal) ? "payment_link" :
        eventType.StartsWith("refund.", StringComparison.Ordinal) ? "refund" : "payment";
    return root.GetProperty("payload").GetProperty(type).GetProperty("entity");
}

static string? GetString(JsonElement element, string property) =>
    element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

static long? GetLong(JsonElement element, string property) =>
    element.TryGetProperty(property, out var value) && value.TryGetInt64(out var number) ? number : null;

static string? GetNestedString(JsonElement element, params string[] path)
{
    foreach (var name in path)
    {
        if (!element.TryGetProperty(name, out element)) return null;
    }
    return element.ValueKind == JsonValueKind.String ? element.GetString() : null;
}

static async Task<string> ApplyWebhookAsync(
    PaymentDbContext db,
    string gateway,
    string? eventId,
    string eventType,
    byte[] rawBody,
    string? paymentIdText,
    string? providerReference,
    string? gatewayPaymentReference,
    long? amountMinor,
    string? currencyCode,
    string? newStatus,
    CancellationToken cancellationToken)
{
    if (string.IsNullOrWhiteSpace(eventId)) return "missing-event-id";
    if (await db.WebhookInbox.AnyAsync(item => item.Gateway == gateway && item.EventId == eventId, cancellationToken))
        return "duplicate";

    await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
    db.WebhookInbox.Add(new WebhookInboxRecord
    {
        Gateway = gateway,
        EventId = eventId,
        EventType = eventType,
        BodySha256 = Convert.ToHexStringLower(SHA256.HashData(rawBody))
    });
    PaymentAttemptRecord? payment = null;
    if (Guid.TryParseExact(paymentIdText, "N", out var paymentId))
        payment = await db.Payments.SingleOrDefaultAsync(item => item.Id == paymentId, cancellationToken);
    payment ??= await db.Payments.SingleOrDefaultAsync(item => item.Gateway == gateway && item.GatewayReference == providerReference, cancellationToken);
    if (payment is null && !string.IsNullOrWhiteSpace(gatewayPaymentReference))
        payment = await db.Payments.SingleOrDefaultAsync(item => item.Gateway == gateway && item.GatewayPaymentReference == gatewayPaymentReference, cancellationToken);

    var amountMismatch = payment is not null && (newStatus is "Captured" or "Refunded") &&
        (amountMinor != payment.AmountMinor || !string.Equals(currencyCode, payment.CurrencyCode, StringComparison.Ordinal));
    if (payment is not null && !amountMismatch && newStatus is not null && CanTransition(payment.Status, newStatus))
    {
        payment.GatewayPaymentReference ??= gatewayPaymentReference;
        if (eventType.StartsWith("checkout.session.", StringComparison.Ordinal) || eventType.StartsWith("payment_link.", StringComparison.Ordinal))
            payment.GatewayReference ??= providerReference;
        if (eventType.StartsWith("refund.", StringComparison.Ordinal))
        {
            var refund = await db.Refunds.SingleOrDefaultAsync(item => item.GatewayRefundReference == providerReference, cancellationToken);
            if (refund is not null)
            {
                refund.Status = newStatus == "Refunded" ? "Refunded" : "Failed";
                refund.UpdatedUtc = DateTimeOffset.UtcNow;
            }
        }
        await AddPaymentStateEventAsync(db, payment, newStatus, cancellationToken);
    }

    try
    {
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
    catch (DbUpdateException exception) when (exception.GetBaseException() is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
    {
        return "duplicate";
    }

    if (amountMismatch) return "amount-mismatch-reconciliation-required";
    return payment is null ? "accepted-for-reconciliation" : "accepted";
}

static bool CanTransition(string current, string next) => current switch
{
    "Captured" => next is "RefundPending" or "Refunded" or "Disputed",
    "RefundPending" => next is "Refunded" or "Captured",
    "Disputed" => next is "Captured" or "Reversed",
    "Failed" => next == "Captured",
    "Refunded" or "Reversed" => false,
    _ => next is "Captured" or "Failed" or "RefundPending" or "Disputed"
};

static async Task AddPaymentStateEventAsync(PaymentDbContext db, PaymentAttemptRecord payment, string status, CancellationToken cancellationToken)
{
    payment.Status = status;
    payment.UpdatedUtc = DateTimeOffset.UtcNow;
    var paymentEvent = new PaymentStateChanged(Guid.NewGuid(), payment.Id, payment.OrderId, status,
        payment.AmountMinor, payment.CurrencyCode, payment.UpdatedUtc);
    db.Outbox.Add(new PaymentOutboxRecord
    {
        EventType = "PaymentStateChanged",
        PayloadJson = JsonSerializer.Serialize(paymentEvent)
    });
    if ((payment.EmailConsented && !string.IsNullOrWhiteSpace(payment.RecipientEmail)) ||
        (payment.SmsConsented && !string.IsNullOrWhiteSpace(payment.RecipientPhone)))
    {
        var notification = new NotificationRequested(Guid.NewGuid(), payment.Id, payment.OrderId, status,
            payment.EmailConsented ? payment.RecipientEmail ?? "" : "",
            payment.SmsConsented ? payment.RecipientPhone : null,
            payment.EmailConsented, payment.SmsConsented,
            payment.CurrencyCode, payment.AmountMinor, payment.UpdatedUtc);
        db.Outbox.Add(new PaymentOutboxRecord
        {
            EventType = "NotificationRequested",
            PayloadJson = JsonSerializer.Serialize(notification)
        });
    }

    await Task.CompletedTask;
}

public partial class Program { }