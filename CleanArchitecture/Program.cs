using CleanArchitecture.Api;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;

var builder = WebApplication.CreateBuilder(args);

var authentication = builder.Configuration.GetSection("Authentication");
var authority = authentication["Authority"];
var requireOriginVerification = builder.Configuration.GetValue<bool>("Edge:RequireOriginVerification");
var originVerifyValue = builder.Configuration["Edge:OriginVerifyValue"];
if (builder.Environment.IsProduction() &&
    (!Uri.TryCreate(authority, UriKind.Absolute, out var authorityUri) || authorityUri.Scheme != Uri.UriSchemeHttps ||
     string.IsNullOrWhiteSpace(authentication["Audience"]) ||
     string.IsNullOrWhiteSpace(authentication["ClientId"]) ||
     authentication.GetValue<bool>("AllowInsecureMetadata")))
{
    throw new InvalidOperationException("Production requires HTTPS OIDC authority, audience, and client ID settings.");
}
if (builder.Environment.IsProduction() && requireOriginVerification && string.IsNullOrWhiteSpace(originVerifyValue))
{
    throw new InvalidOperationException("Edge:OriginVerifyValue is required when origin verification is enabled.");
}

builder.Services.AddControllers();
builder.Services.AddOpenApi();
builder.Services.AddAppDI(builder.Configuration);
builder.Logging.AddJsonConsole();
var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseExceptionHandler();
if (app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}
else if (app.Environment.IsProduction())
{
    app.UseHsts();
}

app.Use(async (context, next) =>
{
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    context.Response.Headers["Content-Security-Policy"] =
        $"default-src 'self'; base-uri 'self'; object-src 'none'; frame-ancestors 'none'; form-action 'self'; " +
        $"script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; connect-src 'self' {GetOrigin(authority)}";
    await next();
});

app.Use(async (context, next) =>
{
    if (!app.Configuration.GetValue<bool>("Edge:RequireOriginVerification") ||
        context.Request.Path.StartsWithSegments("/health", StringComparison.OrdinalIgnoreCase))
    {
        await next();
        return;
    }

    var suppliedValue = context.Request.Headers["X-Origin-Verify"].ToString();
    var requiredValue = app.Configuration["Edge:OriginVerifyValue"];
    if (string.IsNullOrEmpty(requiredValue) || string.IsNullOrEmpty(suppliedValue) ||
        !OriginHeaderMatches(requiredValue, suppliedValue))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsJsonAsync(new
        {
            type = "about:blank",
            title = "Forbidden",
            status = StatusCodes.Status403Forbidden,
            detail = "The request did not arrive through the approved application edge.",
            traceId = context.TraceIdentifier
        }, context.RequestAborted);
        return;
    }

    await next();
});

app.Use(async (context, next) =>
{
    if (app.Configuration.GetValue<bool>("Availability:WriteEnabled") || HttpMethods.IsGet(context.Request.Method) ||
        HttpMethods.IsHead(context.Request.Method) || HttpMethods.IsOptions(context.Request.Method))
    {
        await next();
        return;
    }

    context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
    await context.Response.WriteAsJsonAsync(new
    {
        type = "about:blank",
        title = "Write region unavailable",
        status = StatusCodes.Status503ServiceUnavailable,
        detail = "This region is not the active write region.",
        instance = context.Request.Path,
        traceId = context.TraceIdentifier
    }, context.RequestAborted);
});

if (app.Environment.WebRootFileProvider.GetFileInfo("index.html").Exists)
{
    app.UseDefaultFiles();
    app.UseStaticFiles();
}
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.MapGet("/app-config.json", (IConfiguration configuration) => Results.Json(new
{
    authority = configuration["Authentication:Authority"],
    clientId = configuration["Authentication:ClientId"],
    audience = configuration["Authentication:Audience"],
    scopes = configuration["Authentication:Scopes"],
    resource = configuration["Authentication:Resource"]
})).AllowAnonymous();
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("ready")
}).AllowAnonymous();
if (app.Environment.WebRootFileProvider.GetFileInfo("index.html").Exists)
{
    app.MapFallbackToFile("index.html").AllowAnonymous();
}

static string GetOrigin(string? authority) =>
    Uri.TryCreate(authority, UriKind.Absolute, out var uri) ? uri.GetLeftPart(UriPartial.Authority) : "'self'";

static bool OriginHeaderMatches(string expectedValue, string suppliedValue) =>
    System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(expectedValue)),
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(suppliedValue)));

app.Run();

public partial class Program { }
