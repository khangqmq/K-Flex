using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;
using StackExchange.Redis;

namespace Netflix.Api;

internal sealed class InfrastructureHealthCheck(NpgsqlDataSource postgres, IConnectionMultiplexer redis)
    : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        await using var probe = postgres.CreateCommand("SELECT 1 FROM platform.jobs LIMIT 1");
        await probe.ExecuteScalarAsync(cancellationToken);
        await redis.GetDatabase().PingAsync().WaitAsync(cancellationToken);
        return HealthCheckResult.Healthy();
    }
}
