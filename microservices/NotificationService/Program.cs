using Microsoft.EntityFrameworkCore;
using Microservices.NotificationService;

var builder = WebApplication.CreateBuilder(args);
var connectionString = builder.Configuration.GetConnectionString("Notifications") ?? builder.Configuration["Notifications:ConnectionString"];
var provider = builder.Configuration["Notification:Provider"] ?? "Console";
if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException("Notification database connection is required.");
}
if (builder.Environment.IsProduction() && provider == "Console")
{
    throw new InvalidOperationException("Production requires an approved email/SMS provider; the console sink is development-only.");
}

builder.Services.AddDbContext<NotificationDbContext>(options => options.UseNpgsql(connectionString));
builder.Services.AddSingleton<INotificationDelivery, NotificationDelivery>();
builder.Services.AddSingleton<NotificationWorker>();
builder.Services.AddHostedService(providerServices => providerServices.GetRequiredService<NotificationWorker>());
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();
builder.Logging.AddJsonConsole();

var app = builder.Build();
if (app.Environment.IsDevelopment() && builder.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<NotificationDbContext>().Database.MigrateAsync();
}
app.UseExceptionHandler();
if (app.Environment.IsDevelopment()) app.MapOpenApi();

app.MapGet("/health/live", () => Results.Ok(new { status = "Healthy" })).AllowAnonymous();
app.MapGet("/health/ready", async (NotificationDbContext db, NotificationWorker worker, CancellationToken cancellationToken) =>
{
    var canConnect = await db.Database.CanConnectAsync(cancellationToken);

    return canConnect && worker.IsConnected
        ? Results.Ok(new { status = "Healthy" })
        : Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
}).AllowAnonymous();

app.Run();

public partial class Program { }