using System.Net.Mail;
using System.Security.Claims;
using Microservices.CustomerService;
using Microservices.Contracts;
using Microservices.Identity;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);
var connectionString = builder.Configuration.GetConnectionString("Customers") ?? builder.Configuration["Customers:ConnectionString"];
var authority = builder.Configuration["Authentication:Authority"];
var metadataAddress = builder.Configuration["Authentication:MetadataAddress"];
var audience = builder.Configuration["Authentication:Audience"];
var serviceSecret = builder.Configuration["ServiceAuth:OrderServiceKey"];
if (string.IsNullOrWhiteSpace(connectionString) || string.IsNullOrWhiteSpace(authority) ||
    string.IsNullOrWhiteSpace(audience) || string.IsNullOrWhiteSpace(serviceSecret) || serviceSecret.Length < 32)
{
    throw new InvalidOperationException("Customer database, OIDC, and internal service authentication configuration are required.");
}

builder.Services.AddDbContext<CustomerDbContext>(options => options.UseNpgsql(connectionString));
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
{
    OidcJwtConfiguration.Configure(options, authority, audience, metadataAddress,
        requireHttpsMetadata: !builder.Configuration.GetValue<bool>("Authentication:AllowInsecureMetadata"));
});
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("customers.read", policy => policy.RequireAuthenticatedUser()
        .RequireAssertion(context => HasScope(context.User, "customers.read")));
    options.AddPolicy("customers.write", policy => policy.RequireAuthenticatedUser()
        .RequireAssertion(context => HasScope(context.User, "customers.write")));
});
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();
builder.Logging.AddJsonConsole();

var app = builder.Build();
if (app.Environment.IsDevelopment() && builder.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<CustomerDbContext>().Database.MigrateAsync();
}
app.UseExceptionHandler();
app.UseAuthentication();
app.UseAuthorization();
if (app.Environment.IsDevelopment()) app.MapOpenApi();

app.MapGet("/health/live", () => Results.Ok(new { status = "Healthy" })).AllowAnonymous();
app.MapGet("/health/ready", async (CustomerDbContext db, CancellationToken cancellationToken) =>
{
    var ready = await db.Database.CanConnectAsync(cancellationToken);
    return ready ? Results.Ok(new { status = "Healthy" }) : Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
}).AllowAnonymous();

app.MapPost("/api/customers", async (CreateCustomerProfileRequest request, CustomerDbContext db, CancellationToken cancellationToken) =>
{
    if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 120 ||
        request.Email.Length > 254 || !MailAddress.TryCreate(request.Email, out _) ||
        string.IsNullOrWhiteSpace(request.Phone) || request.Phone.Length > 32)
    {
        return (IResult)Results.Problem("Customer name, email, or phone is invalid.", statusCode: StatusCodes.Status400BadRequest);
    }

    var record = new CustomerRecord
    {
        Name = request.Name.Trim(),
        Email = request.Email.Trim(),
        NormalizedEmail = request.Email.Trim().ToUpperInvariant(),
        Phone = request.Phone.Trim(),
        EmailNotificationsConsented = request.EmailNotificationsConsented,
        SmsNotificationsConsented = request.SmsNotificationsConsented
    };
    db.Customers.Add(record);
    try
    {
        await db.SaveChangesAsync(cancellationToken);
    }
    catch (DbUpdateException exception) when (exception.GetBaseException() is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
    {
        return Results.Conflict(new { title = "Duplicate customer", detail = "A customer with this email already exists." });
    }

    return Results.Created($"/api/customers/{record.Id}", ToContract(record));
}).RequireAuthorization("customers.write");

app.MapGet("/api/customers/{customerId:guid}", async (Guid customerId, CustomerDbContext db, CancellationToken cancellationToken) =>
{
    var customer = await db.Customers.AsNoTracking().SingleOrDefaultAsync(item => item.Id == customerId, cancellationToken);
    return customer is null ? (IResult)Results.NotFound() : Results.Ok(ToContract(customer));
}).RequireAuthorization("customers.read");

var internalGroup = app.MapGroup("/internal/customers").AllowAnonymous();
internalGroup.AddEndpointFilter(async (context, next) =>
{
    var request = context.HttpContext.Request;
    request.EnableBuffering();
    await using var buffer = new MemoryStream();
    await request.Body.CopyToAsync(buffer, request.HttpContext.RequestAborted);
    request.Body.Position = 0;
    if (!long.TryParse(request.Headers["X-Service-Timestamp"], out var timestamp) ||
        !request.Headers.TryGetValue("X-Service-Signature", out var signature) ||
        !ServiceRequestSignature.Verify(request.Method, request.Path.ToUriComponent() + request.QueryString.ToUriComponent(), timestamp,
            buffer.ToArray(), signature.ToString(), serviceSecret))
    {
        return Results.Unauthorized();
    }

    return await next(context);
});
internalGroup.MapGet("/{customerId:guid}", async (Guid customerId, CustomerDbContext db, CancellationToken cancellationToken) =>
{
    var customer = await db.Customers.AsNoTracking().SingleOrDefaultAsync(item => item.Id == customerId, cancellationToken);
    return customer is null ? (IResult)Results.NotFound() : Results.Ok(ToContract(customer));
});

app.Run();

static CustomerProfile ToContract(CustomerRecord customer) =>
    new(customer.Id, customer.Name, customer.Email, customer.Phone,
        customer.EmailNotificationsConsented, customer.SmsNotificationsConsented, customer.Version);

static bool HasScope(ClaimsPrincipal user, string requiredScope) => user.FindAll("scope").Concat(user.FindAll("scp"))
    .SelectMany(claim => claim.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
    .Select(scope => scope[(scope.LastIndexOf('/') + 1)..])
    .Contains(requiredScope, StringComparer.Ordinal);

public partial class Program { }