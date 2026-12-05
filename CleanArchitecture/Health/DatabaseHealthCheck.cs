using CleanArchitecture.Infrastructure.Data;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace CleanArchitecture.Api.Health;

public sealed class DatabaseHealthCheck(AppDbContext dbContext, IConfiguration configuration) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        if (!configuration.GetValue<bool>("Availability:WriteEnabled"))
        {
            return HealthCheckResult.Unhealthy("This region is not the active write region.");
        }

        try
        {
            return await dbContext.Database.CanConnectAsync(cancellationToken)
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Unhealthy("Database is unavailable.");
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return HealthCheckResult.Unhealthy("Database is unavailable.");
        }
    }
}