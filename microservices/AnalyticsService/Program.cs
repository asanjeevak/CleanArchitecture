using System.Security.Claims;
using Microservices.AnalyticsService;
using Microservices.Identity;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using MongoDB.Bson;
using MongoDB.Driver;

var builder = WebApplication.CreateBuilder(args);
var mongoConnection = builder.Configuration["Mongo:ConnectionString"];
var mongoDatabase = builder.Configuration["Mongo:Database"];
var authority = builder.Configuration["Authentication:Authority"];
var metadataAddress = builder.Configuration["Authentication:MetadataAddress"];
var audience = builder.Configuration["Authentication:Audience"];
if (string.IsNullOrWhiteSpace(mongoConnection) || string.IsNullOrWhiteSpace(mongoDatabase) ||
    string.IsNullOrWhiteSpace(authority) || string.IsNullOrWhiteSpace(audience))
{
    throw new InvalidOperationException("Analytics MongoDB and OIDC configuration are required.");
}

builder.Services.AddSingleton<IMongoClient>(_ => new MongoClient(mongoConnection));
builder.Services.AddSingleton(provider => provider.GetRequiredService<IMongoClient>().GetDatabase(mongoDatabase));
builder.Services.AddSingleton(provider => provider.GetRequiredService<IMongoDatabase>().GetCollection<OrderProjectionDocument>("order-projections"));
builder.Services.AddHostedService<ProjectionIndexInitializer>();
builder.Services.AddSingleton<OrderProjectionWorker>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<OrderProjectionWorker>());
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
{
    OidcJwtConfiguration.Configure(options, authority, audience, metadataAddress,
        requireHttpsMetadata: !builder.Configuration.GetValue<bool>("Authentication:AllowInsecureMetadata"));
});
builder.Services.AddAuthorization(options => options.AddPolicy("orders.read", policy => policy
    .RequireAuthenticatedUser().RequireAssertion(context => HasScope(context.User, "orders.read"))));
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();
builder.Logging.AddJsonConsole();

var app = builder.Build();
app.UseExceptionHandler();
app.UseAuthentication();
app.UseAuthorization();
if (app.Environment.IsDevelopment()) app.MapOpenApi();

app.MapGet("/health/live", () => Results.Ok(new { status = "Healthy" })).AllowAnonymous();
app.MapGet("/health/ready", async (IMongoDatabase database, OrderProjectionWorker worker, CancellationToken cancellationToken) =>
{
    await database.RunCommandAsync<BsonDocument>(new BsonDocument("ping", 1), cancellationToken: cancellationToken);
    return worker.IsConnected
        ? Results.Ok(new { status = "Healthy" })
        : Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
}).AllowAnonymous();

app.MapGet("/api/analytics/orders/{orderId:guid}", async (Guid orderId,
    IMongoCollection<OrderProjectionDocument> projections, CancellationToken cancellationToken) =>
{
    var order = await projections.Find(item => item.OrderId == orderId.ToString("N")).FirstOrDefaultAsync(cancellationToken);
    return order is null ? (IResult)Results.NotFound() : Results.Ok(order);
}).RequireAuthorization("orders.read");

app.MapGet("/api/analytics/daily-order-value", async (DateOnly? from, DateOnly? to,
    IMongoCollection<OrderProjectionDocument> projections, CancellationToken cancellationToken) =>
{
    var startDay = from ?? DateOnly.FromDateTime(DateTime.UtcNow.Date.AddDays(-6));
    var endDay = to ?? DateOnly.FromDateTime(DateTime.UtcNow.Date);
    if (endDay < startDay || endDay.DayNumber - startDay.DayNumber > 30)
    {
        return Results.Problem("Choose a date range of at most 31 days.", statusCode: StatusCodes.Status400BadRequest);
    }

    var start = startDay.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
    var end = endDay.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
    var pipeline = new[]
    {
        new BsonDocument("$match", new BsonDocument("CreatedUtc", new BsonDocument { ["$gte"] = start, ["$lt"] = end })),
        new BsonDocument("$group", new BsonDocument
        {
            ["_id"] = new BsonDocument
            {
                ["day"] = new BsonDocument("$dateToString", new BsonDocument
                {
                    ["format"] = "%Y-%m-%d",
                    ["date"] = "$CreatedUtc",
                    ["timezone"] = "UTC"
                }),
                ["currency"] = "$CurrencyCode"
            },
            ["orderCount"] = new BsonDocument("$sum", 1),
            ["submittedOrderValueMinor"] = new BsonDocument("$sum", "$TotalMinor")
        }),
        new BsonDocument("$sort", new BsonDocument { ["_id.day"] = 1, ["_id.currency"] = 1 })
    };

    var rows = await projections.Aggregate<BsonDocument>(pipeline).ToListAsync(cancellationToken);
    return Results.Ok(rows.Select(row => new
    {
        day = row["_id"]["day"].AsString,
        currency = row["_id"]["currency"].AsString,
        orderCount = row["orderCount"].ToInt64(),
        submittedOrderValueMinor = row["submittedOrderValueMinor"].ToInt64()
    }));
}).RequireAuthorization("orders.read");

app.Run();

static bool HasScope(ClaimsPrincipal user, string requiredScope) => user.FindAll("scope").Concat(user.FindAll("scp"))
    .SelectMany(claim => claim.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
    .Select(scope => scope[(scope.LastIndexOf('/') + 1)..])
    .Contains(requiredScope, StringComparer.Ordinal);

public partial class Program { }