using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microservices.OrderService;
using Microservices.Contracts;
using Microservices.Identity;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
var connectionString = builder.Configuration.GetConnectionString("Orders") ?? builder.Configuration["Orders:ConnectionString"];
var authority = builder.Configuration["Authentication:Authority"];
var metadataAddress = builder.Configuration["Authentication:MetadataAddress"];
var audience = builder.Configuration["Authentication:Audience"];
if (string.IsNullOrWhiteSpace(connectionString) || string.IsNullOrWhiteSpace(authority) || string.IsNullOrWhiteSpace(audience))
{
    throw new InvalidOperationException("Order database and OIDC configuration are required.");
}

builder.Services.AddDbContext<OrderDbContext>(options => options.UseNpgsql(connectionString));
builder.Services.AddHostedService<OrderOutboxPublisher>();
builder.Services.AddSingleton<PaymentStateConsumer>();
builder.Services.AddHostedService(serviceProvider => serviceProvider.GetRequiredService<PaymentStateConsumer>());
builder.Services.AddHttpClient<CustomerProfileClient>((provider, client) =>
{
    var baseAddress = provider.GetRequiredService<IConfiguration>()["Customers:BaseUrl"]
        ?? throw new InvalidOperationException("Customers:BaseUrl is required.");
    client.BaseAddress = new Uri(baseAddress, UriKind.Absolute);
    client.Timeout = TimeSpan.FromSeconds(5);
});
builder.Services.AddHttpClient<CatalogQuoteClient>((provider, client) =>
{
    var baseAddress = provider.GetRequiredService<IConfiguration>()["Catalog:BaseUrl"]
        ?? throw new InvalidOperationException("Catalog:BaseUrl is required.");
    client.BaseAddress = new Uri(baseAddress, UriKind.Absolute);
    client.Timeout = TimeSpan.FromSeconds(5);
});
builder.Services.AddHttpClient<PaymentServiceClient>((provider, client) =>
{
    var baseAddress = provider.GetRequiredService<IConfiguration>()["Payments:BaseUrl"]
        ?? throw new InvalidOperationException("Payments:BaseUrl is required.");
    client.BaseAddress = new Uri(baseAddress, UriKind.Absolute);
    client.Timeout = TimeSpan.FromSeconds(10);
});
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
{
    OidcJwtConfiguration.Configure(options, authority, audience, metadataAddress,
        requireHttpsMetadata: !builder.Configuration.GetValue<bool>("Authentication:AllowInsecureMetadata"));
});
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("orders.read", policy => policy.RequireAuthenticatedUser()
        .RequireAssertion(context => HasScope(context.User, "orders.read")));
    options.AddPolicy("orders.write", policy => policy.RequireAuthenticatedUser()
        .RequireAssertion(context => HasScope(context.User, "orders.write")));
    options.AddPolicy("catalog.write", policy => policy.RequireAuthenticatedUser()
        .RequireAssertion(context => HasScope(context.User, "catalog.write")));
});
builder.Services.AddProblemDetails();
builder.Services.AddHealthChecks();
builder.Services.AddOpenApi();
builder.Logging.AddJsonConsole();

var app = builder.Build();
if (app.Environment.IsDevelopment() && builder.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<OrderDbContext>().Database.MigrateAsync();
}
app.UseExceptionHandler();
app.UseAuthentication();
app.UseAuthorization();
if (app.Environment.IsDevelopment()) app.MapOpenApi();

app.MapGet("/health/live", () => Results.Ok(new { status = "Healthy" })).AllowAnonymous();
app.MapGet("/health/ready", async (OrderDbContext db, PaymentStateConsumer paymentStateConsumer, CancellationToken cancellationToken) =>
{
    if (!await db.Database.CanConnectAsync(cancellationToken) || !paymentStateConsumer.IsConnected)
    {
        return Results.Json(new { status = "Unhealthy", dependency = "database-or-payment-events" }, statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    return Results.Ok(new { status = "Healthy" });
}).AllowAnonymous();
app.MapGet("/payment-return", () => Results.Content(
    "<main><h1>Payment return received</h1><p>Payment status is confirmed by the signed provider webhook. Refresh the order payment status from the client; this page is not proof of settlement.</p></main>",
    "text/html")).AllowAnonymous();

app.MapPut("/api/inventory/{productId}", async (string productId, int availableQuantity,
    OrderDbContext db, CancellationToken cancellationToken) =>
{
    if (!Guid.TryParse(productId, out _) || availableQuantity < 0)
    {
        return Results.Problem("A valid product ID and non-negative stock are required.", statusCode: StatusCodes.Status400BadRequest);
    }

    var row = await db.Inventory.FindAsync([productId], cancellationToken);
    if (row is null)
    {
        db.Inventory.Add(new InventoryRecord { ProductId = productId, AvailableQuantity = availableQuantity });
    }
    else
    {
        row.AvailableQuantity = availableQuantity;
    }

    try
    {
        await db.SaveChangesAsync(cancellationToken);
    }
    catch (DbUpdateException)
    {
        return Results.Conflict(new { title = "Inventory conflict", detail = "Inventory was concurrently initialized; retry after reading its current value." });
    }

    return Results.NoContent();
}).RequireAuthorization("catalog.write");

app.MapGet("/api/inventory/{productId}", async (string productId, OrderDbContext db, CancellationToken cancellationToken) =>
{
    var stock = await db.Inventory.AsNoTracking().SingleOrDefaultAsync(item => item.ProductId == productId, cancellationToken);
    return stock is null ? (IResult)Results.NotFound() : Results.Ok(new { stock.ProductId, stock.AvailableQuantity });
}).RequireAuthorization("catalog.read");

app.MapPost("/api/orders", async (PlaceOrderRequest request, HttpRequest httpRequest, OrderDbContext db,
    CustomerProfileClient customers, CatalogQuoteClient catalog, CancellationToken cancellationToken) =>
{
    var idempotencyKey = httpRequest.Headers["Idempotency-Key"].ToString();
    if (request.CustomerId == Guid.Empty || request.Items is null || request.Items.Count is < 1 or > 50 ||
        string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 128 ||
        request.Items.Any(item => !Guid.TryParse(item.ProductId, out _) || item.Quantity is < 1 or > 1000 || item.CatalogVersion < 1) ||
        request.Items.Select(item => item.ProductId).Distinct(StringComparer.Ordinal).Count() != request.Items.Count)
    {
        return (IResult)Results.Problem("The order request is invalid.", statusCode: StatusCodes.Status400BadRequest);
    }

    var requestHash = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(request)));
    var priorOrder = await db.Orders.AsNoTracking().Include(order => order.Items)
        .SingleOrDefaultAsync(order => order.IdempotencyKey == idempotencyKey, cancellationToken);
    if (priorOrder is not null)
    {
        return priorOrder.RequestHash == requestHash
            ? Results.Ok(ToSummary(priorOrder))
            : Results.Conflict(new { title = "Idempotency conflict", detail = "This key was already used for a different order request." });
    }

    CustomerProfile? customer;
    try
    {
        customer = await customers.GetAsync(request.CustomerId, cancellationToken);
    }
    catch (HttpRequestException)
    {
        return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
    }
    if (customer is null) return Results.NotFound(new { title = "Customer not found" });

    var products = await Task.WhenAll(request.Items.Select(item => catalog.GetAsync(item.ProductId, cancellationToken)));
    if (products.Any(product => product is null))
    {
        return Results.NotFound(new { title = "Catalog product not found" });
    }

    var productById = products.ToDictionary(product => product!.Id, product => product!);
    foreach (var item in request.Items)
    {
        if (productById[item.ProductId].Version != item.CatalogVersion)
        {
            return Results.Conflict(new { title = "Catalog changed", detail = "Refresh the cart and confirm the current catalog price." });
        }
    }

    var currencies = products.Select(product => product!.CurrencyCode).Distinct(StringComparer.Ordinal).ToArray();
    if (currencies.Length != 1)
    {
        return Results.Problem("An order cannot mix currencies.", statusCode: StatusCodes.Status400BadRequest);
    }

    var lines = request.Items.Select(item =>
    {
        var product = productById[item.ProductId];
        return new OrderLineRecord
        {
            ProductId = product.Id,
            ProductName = product.Name,
            UnitPriceMinor = product.PriceMinor,
            CurrencyCode = product.CurrencyCode,
            Quantity = item.Quantity,
            CatalogVersion = product.Version
        };
    }).ToList();
    long totalMinor;
    try
    {
        totalMinor = lines.Aggregate(0L, (total, line) => checked(total + checked(line.UnitPriceMinor * line.Quantity)));
    }
    catch (OverflowException)
    {
        return Results.Problem("Order total is outside the supported money range.", statusCode: StatusCodes.Status400BadRequest);
    }

    var order = new OrderRecord
    {
        CustomerId = request.CustomerId,
        IdempotencyKey = idempotencyKey,
        RequestHash = requestHash,
        RecipientEmail = customer.EmailNotificationsConsented ? customer.Email : null,
        RecipientPhone = customer.SmsNotificationsConsented ? customer.Phone : null,
        EmailNotificationsConsented = customer.EmailNotificationsConsented,
        SmsNotificationsConsented = customer.SmsNotificationsConsented,
        CurrencyCode = currencies[0],
        TotalMinor = totalMinor,
        Items = lines
    };

    try
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        foreach (var item in request.Items.OrderBy(item => item.ProductId, StringComparer.Ordinal))
        {
            var affected = await db.Inventory
                .Where(stock => stock.ProductId == item.ProductId && stock.AvailableQuantity >= item.Quantity)
                .ExecuteUpdateAsync(setters => setters.SetProperty(
                    stock => stock.AvailableQuantity,
                    stock => stock.AvailableQuantity - item.Quantity), cancellationToken);
            if (affected != 1)
            {
                return Results.Conflict(new { title = "Insufficient inventory", detail = "One or more requested quantities are no longer available." });
            }
        }

        db.Orders.Add(order);
        db.Outbox.Add(new OutboxRecord
        {
            EventType = "OrderPlaced",
            PayloadJson = JsonSerializer.Serialize(ToSummary(order))
        });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Results.Created($"/api/orders/{order.Id}", ToSummary(order));
    }
    catch (DbUpdateException)
    {
        db.ChangeTracker.Clear();
        var existing = await db.Orders.AsNoTracking().Include(item => item.Items)
            .SingleOrDefaultAsync(item => item.IdempotencyKey == idempotencyKey, cancellationToken);
        if (existing is null) throw;
        return existing.RequestHash == requestHash
            ? Results.Ok(ToSummary(existing))
            : Results.Conflict(new { title = "Idempotency conflict", detail = "This key was already used for a different order request." });
    }
}).RequireAuthorization("orders.write");

app.MapPost("/api/orders/{orderId:guid}/payment-session", async (Guid orderId, CreatePaymentSessionRequest request,
    HttpRequest httpRequest, OrderDbContext db, PaymentServiceClient payments, IConfiguration configuration,
    CancellationToken cancellationToken) =>
{
    var clientKey = httpRequest.Headers["Idempotency-Key"].ToString();
    if (string.IsNullOrWhiteSpace(clientKey) || clientKey.Length is < 8 or > 80)
    {
        return (IResult)Results.Problem("Provide an 8–80 character Idempotency-Key.", statusCode: StatusCodes.Status400BadRequest);
    }

    var order = await db.Orders.AsNoTracking().Include(item => item.Items)
        .SingleOrDefaultAsync(item => item.Id == orderId, cancellationToken);
    if (order is null) return Results.NotFound();
    if (order.Status != "PendingPayment")
    {
        return Results.Conflict(new { title = "Order is not payable", detail = "Only a pending-payment order can start checkout." });
    }

    var successUrl = configuration["Payments:SuccessUrl"];
    var cancelUrl = configuration["Payments:CancelUrl"];
    if (string.IsNullOrWhiteSpace(successUrl) || string.IsNullOrWhiteSpace(cancelUrl))
    {
        return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
    }

    var paymentRequest = new CreatePaymentRequest(order.Id, $"{order.Id:N}:{clientKey}", order.TotalMinor,
        order.CurrencyCode, request.Gateway, request.Method, successUrl, cancelUrl,
        order.RecipientEmail, order.RecipientPhone, order.EmailNotificationsConsented, order.SmsNotificationsConsented);
    try
    {
        var session = await payments.CreateSessionAsync(paymentRequest, cancellationToken);
        return Results.Ok(session);
    }
    catch (HttpRequestException)
    {
        return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
    }
}).RequireAuthorization("orders.write");

app.MapGet("/api/orders/{orderId:guid}/payment", async (Guid orderId, OrderDbContext db,
    PaymentServiceClient payments, CancellationToken cancellationToken) =>
{
    var exists = await db.Orders.AsNoTracking().AnyAsync(order => order.Id == orderId, cancellationToken);
    if (!exists) return (IResult)Results.NotFound();
    try
    {
        var payment = await payments.GetByOrderIdAsync(orderId, cancellationToken);
        return payment is null ? Results.NotFound() : Results.Ok(payment);
    }
    catch (HttpRequestException)
    {
        return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
    }
}).RequireAuthorization("orders.read");

app.MapPost("/api/orders/{orderId:guid}/refund", async (Guid orderId, HttpRequest httpRequest,
    OrderDbContext db, PaymentServiceClient payments, CancellationToken cancellationToken) =>
{
    var idempotencyKey = httpRequest.Headers["Idempotency-Key"].ToString();
    if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length is < 8 or > 80)
    {
        return (IResult)Results.Problem("Provide an 8–80 character Idempotency-Key.", statusCode: StatusCodes.Status400BadRequest);
    }

    if (!await db.Orders.AsNoTracking().AnyAsync(order => order.Id == orderId, cancellationToken))
    {
        return Results.NotFound();
    }

    try
    {
        var payment = await payments.GetByOrderIdAsync(orderId, cancellationToken);
        if (payment is null || payment.Status != "Captured")
        {
            return Results.Conflict(new { title = "Payment is not refundable", detail = "Only a captured payment can be refunded." });
        }

        var refund = await payments.CreateFullRefundAsync(payment.Id, idempotencyKey, cancellationToken);
        return Results.Accepted($"/api/orders/{orderId}/payment", refund);
    }
    catch (HttpRequestException)
    {
        return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
    }
}).RequireAuthorization("orders.write");

app.MapGet("/api/orders/{orderId:guid}", async (Guid orderId, OrderDbContext db, CancellationToken cancellationToken) =>
{
    var order = await db.Orders.AsNoTracking().Include(item => item.Items)
        .SingleOrDefaultAsync(item => item.Id == orderId, cancellationToken);
    return order is null ? (IResult)Results.NotFound() : Results.Ok(ToSummary(order));
}).RequireAuthorization("orders.read");

app.Run();

static bool HasScope(ClaimsPrincipal user, string requiredScope) => user.FindAll("scope").Concat(user.FindAll("scp"))
    .SelectMany(claim => claim.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
    .Select(scope => scope[(scope.LastIndexOf('/') + 1)..])
    .Contains(requiredScope, StringComparer.Ordinal);

static OrderSummary ToSummary(OrderRecord order) =>
    new(order.Id, order.CustomerId, order.Status, order.CurrencyCode, order.TotalMinor,
        order.Items.Select(item => new OrderItemSnapshot(item.ProductId, item.ProductName, item.UnitPriceMinor,
            item.CurrencyCode, item.Quantity, item.CatalogVersion)).ToArray(), order.CreatedUtc);

public partial class Program { }