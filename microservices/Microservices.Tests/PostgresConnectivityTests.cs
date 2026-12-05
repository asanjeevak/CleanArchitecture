using Npgsql;
using Xunit;

namespace Microservices.Tests;

public sealed class PostgresConnectivityTests
{
    [MicroservicesPostgresFact]
    public async Task Configured_postgres_connection_is_usable_over_tcp()
    {
        var connectionString = Environment.GetEnvironmentVariable("MICROSERVICES_TEST_POSTGRES_CONNECTION")!;
        var parsed = new NpgsqlConnectionStringBuilder(connectionString);
        Assert.Equal(Environment.GetEnvironmentVariable("MICROSERVICES_POSTGRES_PASSWORD"), parsed.Password);
        await using var connection = new NpgsqlConnection(parsed.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT current_database()";
        var database = (string?)await command.ExecuteScalarAsync();

        Assert.StartsWith("ca_microservices_", database, StringComparison.Ordinal);
    }
}

public sealed class MicroservicesPostgresFactAttribute : FactAttribute
{
    public MicroservicesPostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MICROSERVICES_TEST_POSTGRES_CONNECTION")) ||
            !string.Equals(Environment.GetEnvironmentVariable("RUN_DATABASE_INTEGRATION_TESTS"), "true", StringComparison.OrdinalIgnoreCase))
        {
            Skip = "Set RUN_DATABASE_INTEGRATION_TESTS=true and MICROSERVICES_TEST_POSTGRES_CONNECTION to run against disposable PostgreSQL.";
        }
    }
}