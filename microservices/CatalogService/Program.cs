using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.RateLimiting;
using Microservices.CatalogService;
using Microservices.Contracts;
using Microservices.Identity;
using MongoDB.Bson;
using MongoDB.Driver;
using Microsoft.AspNetCore.Authentication.JwtBearer;

var builder = WebApplication.CreateBuilder(args);
var mongoConnection = builder.Configuration["Mongo:ConnectionString"];
var mongoDatabase = builder.Configuration["Mongo:Database"];
var authority = builder.Configuration["Authentication:Authority"];
var metadataAddress = builder.Configuration["Authentication:MetadataAddress"];
var audience = builder.Configuration["Authentication:Audience"];
var configuredAuthorizationMode = builder.Configuration["Authorization:EnforcementMode"];
if (string.IsNullOrWhiteSpace(mongoConnection) || string.IsNullOrWhiteSpace(mongoDatabase) ||
    string.IsNullOrWhiteSpace(authority) || string.IsNullOrWhiteSpace(audience) ||
    !Enum.TryParse<CatalogAuthorizationMode>(configuredAuthorizationMode, true, out var authorizationMode) ||
    !Enum.IsDefined(authorizationMode))
{
    throw new InvalidOperationException("Mongo, OIDC, and a valid Authorization:EnforcementMode are required.");
}

var authorizationAudience = builder.Configuration["Authorization:Audience"] ?? audience;
var tokenEndpoint = builder.Configuration["Authorization:TokenEndpoint"];
var remoteDecisionConcurrencyLimit = builder.Configuration.GetValue("Authorization:RemoteDecisionConcurrencyLimit", 64);
if (authorizationMode == CatalogAuthorizationMode.RemoteDecision &&
    (!Uri.TryCreate(tokenEndpoint, UriKind.Absolute, out var tokenEndpointUri) ||
     (builder.Environment.IsProduction() && tokenEndpointUri.Scheme != Uri.UriSchemeHttps) ||
     remoteDecisionConcurrencyLimit is < 1 or > 1000))
{
    throw new InvalidOperationException("RemoteDecision requires a valid token endpoint, HTTPS outside development, and a concurrency limit between 1 and 1000.");
}

var authorizationSettings = new CatalogAuthorizationSettings(
    tokenEndpoint,
    authorizationAudience,
    remoteDecisionConcurrencyLimit);

builder.Services.AddSingleton<IMongoClient>(_ => new MongoClient(MongoClientSettings.FromConnectionString(mongoConnection)));
builder.Services.AddSingleton(provider => provider.GetRequiredService<IMongoClient>().GetDatabase(mongoDatabase));
builder.Services.AddSingleton(provider => provider.GetRequiredService<IMongoDatabase>().GetCollection<CatalogProductDocument>("products"));
builder.Services.AddHostedService<CatalogIndexInitializer>();
builder.Services.AddSingleton(authorizationSettings);
builder.Services.AddHttpContextAccessor();
builder.Services.AddHttpClient<RemoteAuthorizationDecisionClient>(client => client.Timeout = TimeSpan.FromSeconds(2));
if (authorizationMode == CatalogAuthorizationMode.TokenPermissions)
{
    builder.Services.AddSingleton<ICatalogAuthorizationEvaluator, TokenPermissionAuthorizationEvaluator>();
}
else
{
    builder.Services.AddScoped<ICatalogAuthorizationEvaluator, RemoteDecisionAuthorizationEvaluator>();
}
builder.Services.AddScoped<IAuthorizationHandler, CatalogPermissionHandler>();
builder.Services.AddRateLimiter(options => options.AddConcurrencyLimiter("remote-catalog-authorization", limiter =>
{
    limiter.PermitLimit = remoteDecisionConcurrencyLimit;
    limiter.QueueLimit = 0;
    limiter.QueueProcessingOrder = QueueProcessingOrder.OldestFirst;
}));
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
{
    OidcJwtConfiguration.Configure(options, authority, audience, metadataAddress,
        requireHttpsMetadata: !builder.Configuration.GetValue<bool>("Authentication:AllowInsecureMetadata"));
});
var enforceCoarseScopes = authorizationMode == CatalogAuthorizationMode.RemoteDecision;
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("catalog.read", policy =>
    {
        policy.RequireAuthenticatedUser();
        if (enforceCoarseScopes) policy.RequireAssertion(context => HasScope(context.User, "catalog.read"));
        policy.AddRequirements(new CatalogPermissionRequirement("catalog/products", "read"));
    });
    options.AddPolicy("catalog.write", policy =>
    {
        policy.RequireAuthenticatedUser();
        if (enforceCoarseScopes) policy.RequireAssertion(context => HasScope(context.User, "catalog.write"));
        policy.AddRequirements(new CatalogPermissionRequirement("catalog/products", "update"));
    });
});
builder.Services.AddHealthChecks();
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();
builder.Logging.AddJsonConsole();

var app = builder.Build();
app.UseExceptionHandler();
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();
if (app.Environment.IsDevelopment()) app.MapOpenApi();

app.MapGet("/health/live", () => Results.Ok(new { status = "Healthy" })).AllowAnonymous();
app.MapGet("/health/ready", async (IMongoDatabase database, CancellationToken cancellationToken) =>
{
    await database.RunCommandAsync<BsonDocument>(new BsonDocument("ping", 1), cancellationToken: cancellationToken);
    return Results.Ok(new { status = "Healthy" });
}).AllowAnonymous();

var catalogRead = app.MapGroup("/api/catalog").RequireAuthorization("catalog.read");
var catalogWrite = app.MapGroup("/api/catalog").RequireAuthorization("catalog.write");
if (authorizationMode == CatalogAuthorizationMode.RemoteDecision)
{
    catalogRead.RequireRateLimiting("remote-catalog-authorization");
    catalogWrite.RequireRateLimiting("remote-catalog-authorization");
}

catalogRead.MapGet("/products", async (string? sku, int? limit, IMongoCollection<CatalogProductDocument> products,
    CancellationToken cancellationToken) =>
{
    var boundedLimit = Math.Clamp(limit ?? 50, 1, 100);
    var filter = string.IsNullOrWhiteSpace(sku)
        ? FilterDefinition<CatalogProductDocument>.Empty
        : Builders<CatalogProductDocument>.Filter.Eq(product => product.Sku, NormalizeSku(sku));
    var results = await products.Find(filter).SortBy(product => product.Sku).Limit(boundedLimit).ToListAsync(cancellationToken);
    return Results.Ok(results.Select(ToContract));
});

catalogRead.MapGet("/products/{id}", async (string id, IMongoCollection<CatalogProductDocument> products,
    CancellationToken cancellationToken) =>
{
    var product = await products.Find(item => item.Id == id).FirstOrDefaultAsync(cancellationToken);
    return product is null ? (IResult)Results.NotFound() : Results.Ok(ToContract(product));
});

catalogWrite.MapPost("/products", async (CreateCatalogProductRequest request,
    IMongoCollection<CatalogProductDocument> products, CancellationToken cancellationToken) =>
{
    var validation = Validate(request.Sku, request.Name, request.PriceMinor, request.CurrencyCode, request.Attributes);
    if (validation is not null) return (IResult)Results.Problem(validation, statusCode: StatusCodes.Status400BadRequest);

    var document = new CatalogProductDocument
    {
        Sku = NormalizeSku(request.Sku),
        Name = request.Name.Trim(),
        PriceMinor = request.PriceMinor,
        CurrencyCode = request.CurrencyCode,
        Attributes = new Dictionary<string, string>(request.Attributes, StringComparer.OrdinalIgnoreCase),
        Version = 1,
        UpdatedUtc = DateTimeOffset.UtcNow
    };
    try
    {
        await products.InsertOneAsync(document, cancellationToken: cancellationToken);
    }
    catch (MongoWriteException exception) when (exception.WriteError?.Category == ServerErrorCategory.DuplicateKey)
    {
        return Results.Conflict(new { title = "Duplicate SKU", detail = "A product with this SKU already exists." });
    }

    return Results.Created($"/api/catalog/products/{document.Id}", ToContract(document));
});

catalogWrite.MapPut("/products/{id}", async (string id, UpdateCatalogProductRequest request,
    IMongoCollection<CatalogProductDocument> products, CancellationToken cancellationToken) =>
{
    var validation = Validate("valid", request.Name, request.PriceMinor, request.CurrencyCode, request.Attributes);
    if (validation is not null || request.ExpectedVersion < 1)
    {
        return (IResult)Results.Problem(validation ?? "ExpectedVersion must be positive.", statusCode: StatusCodes.Status400BadRequest);
    }

    var filter = Builders<CatalogProductDocument>.Filter.Eq(product => product.Id, id) &
                 Builders<CatalogProductDocument>.Filter.Eq(product => product.Version, request.ExpectedVersion);
    var update = Builders<CatalogProductDocument>.Update
        .Set(product => product.Name, request.Name.Trim())
        .Set(product => product.PriceMinor, request.PriceMinor)
        .Set(product => product.CurrencyCode, request.CurrencyCode)
        .Set(product => product.Attributes, new Dictionary<string, string>(request.Attributes, StringComparer.OrdinalIgnoreCase))
        .Set(product => product.UpdatedUtc, DateTimeOffset.UtcNow)
        .Inc(product => product.Version, 1);
    var result = await products.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
    if (result.MatchedCount == 0)
    {
        var exists = await products.Find(product => product.Id == id).AnyAsync(cancellationToken);
        if (exists)
        {
            return Results.Conflict(new { title = "Version conflict", detail = "Reload the product and retry your update." });
        }

        return Results.NotFound();
    }

    var updated = await products.Find(product => product.Id == id).FirstAsync(cancellationToken);
    return Results.Ok(ToContract(updated));
});

var internalGroup = app.MapGroup("/internal/catalog").AllowAnonymous();
internalGroup.AddEndpointFilter(async (context, next) =>
{
    var secret = app.Configuration["ServiceAuth:CatalogQuoteSecret"];
    if (string.IsNullOrEmpty(secret)) return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

    var request = context.HttpContext.Request;
    request.EnableBuffering();
    await using var buffer = new MemoryStream();
    await request.Body.CopyToAsync(buffer, request.HttpContext.RequestAborted);
    request.Body.Position = 0;
    if (!long.TryParse(request.Headers["X-Service-Timestamp"], out var timestamp) ||
        !request.Headers.TryGetValue("X-Service-Signature", out var signature) ||
        !ServiceRequestSignature.Verify(request.Method, request.Path.ToUriComponent() + request.QueryString.ToUriComponent(), timestamp,
            buffer.ToArray(), signature.ToString(), secret))
    {
        return Results.Unauthorized();
    }

    return await next(context);
});
internalGroup.MapGet("/products/{id}", async (string id, IMongoCollection<CatalogProductDocument> products,
    CancellationToken cancellationToken) =>
{
    var product = await products.Find(item => item.Id == id).FirstOrDefaultAsync(cancellationToken);
    return product is null ? Results.NotFound() : Results.Ok(ToContract(product));
});

app.Run();

static bool HasScope(ClaimsPrincipal user, string requiredScope) => user.FindAll("scope").Concat(user.FindAll("scp"))
    .SelectMany(claim => claim.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
    .Select(scope => scope[(scope.LastIndexOf('/') + 1)..])
    .Contains(requiredScope, StringComparer.Ordinal);

static CatalogProduct ToContract(CatalogProductDocument product) =>
    new(product.Id, product.Sku, product.Name, product.PriceMinor, product.CurrencyCode, product.Attributes, product.Version);

static string? Validate(string sku, string name, long priceMinor, string currencyCode, IReadOnlyDictionary<string, string>? attributes)
{
    if (string.IsNullOrWhiteSpace(sku) || sku.Length > 64) return "SKU is required and must be 64 characters or fewer.";
    if (string.IsNullOrWhiteSpace(name) || name.Length > 160) return "Product name is required and must be 160 characters or fewer.";
    if (priceMinor <= 0) return "PriceMinor must be positive.";
    if (currencyCode is not ("USD" or "INR")) return "This sample currently supports USD and INR price units only.";
    if (attributes is null) return "Attributes are required (use an empty object when none are defined).";
    if (attributes.Count > 32 || attributes.Any(attribute => string.IsNullOrWhiteSpace(attribute.Key) || attribute.Key.Length > 48 || attribute.Value.Length > 256))
        return "Attributes are limited to 32 entries with bounded keys and values.";
    return null;
}

static string NormalizeSku(string sku) => sku.Trim().ToUpperInvariant();

public partial class Program { }