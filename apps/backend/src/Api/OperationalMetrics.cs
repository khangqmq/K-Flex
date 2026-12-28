using System.Collections.Concurrent;
using System.Text;
using Netflix.Modules.Billing;
using Npgsql;
using StackExchange.Redis;

namespace Netflix.Api;

internal sealed class OperationalMetrics(NpgsqlDataSource database, SubscriptionStore billing, PlaybackLeases playback)
{
    private sealed class Counter
    {
        public long Total;
    }

    private readonly ConcurrentDictionary<(string Route, string Method, int Status), Counter> requests = new();
    private long hits;
    private long misses;
    private long loads;
    private long successesAndClientErrors;
    private long serverErrors;

    public void Request(string route, string method, int status)
    {
        Interlocked.Increment(ref requests.GetOrAdd((route, method, status), static _ => new Counter()).Total);
        if (status >= 500)
            Interlocked.Increment(ref serverErrors);
        else
            Interlocked.Increment(ref successesAndClientErrors);
    }

    public void CacheHit() => Interlocked.Increment(ref hits);
    public void CacheMiss() => Interlocked.Increment(ref misses);
    public void CacheLoad() => Interlocked.Increment(ref loads);

    public async Task<IResult> ExportAsync(CancellationToken cancellation)
    {
        var output = new StringBuilder();
        output.AppendLine("# TYPE netflix_http_requests_total counter");
        foreach (var (key, count) in requests.ToArray())
        {
            var route = key.Route.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n");
            output.AppendLine(FormattableString.Invariant(
                $"netflix_http_requests_total{{route=\"{route}\",method=\"{key.Method}\",status=\"{key.Status}\"}} {Interlocked.Read(ref count.Total)}"));
        }
        output.AppendLine("# TYPE netflix_http_responses_total counter");
        output.AppendLine(FormattableString.Invariant(
            $"netflix_http_responses_total{{class=\"5xx\"}} {Interlocked.Read(ref serverErrors)}"));
        output.AppendLine(FormattableString.Invariant(
            $"netflix_http_responses_total{{class=\"other\"}} {Interlocked.Read(ref successesAndClientErrors)}"));
        output.AppendLine("# TYPE netflix_catalog_cache_lookups_total counter");
        output.AppendLine(FormattableString.Invariant(
            $"netflix_catalog_cache_lookups_total{{result=\"hit\"}} {Interlocked.Read(ref hits)}"));
        output.AppendLine(FormattableString.Invariant(
            $"netflix_catalog_cache_lookups_total{{result=\"miss\"}} {Interlocked.Read(ref misses)}"));
        output.AppendLine("# TYPE netflix_catalog_cache_loads_total counter");
        output.AppendLine(FormattableString.Invariant($"netflix_catalog_cache_loads_total {Interlocked.Read(ref loads)}"));

        try
        {
            var shared = await CollectDatabaseAsync(cancellation);
            output.Append(shared);
            output.AppendLine("netflix_metrics_database_up 1");
        }
        catch (NpgsqlException) when (!cancellation.IsCancellationRequested)
        {
            output.AppendLine("netflix_metrics_database_up 0");
        }
        try
        {
            output.AppendLine(FormattableString.Invariant($"netflix_playback_streams_active {await playback.Count()}"));
        }
        catch (RedisException)
        {
            output.AppendLine("# Active stream metrics unavailable");
        }
        return Results.Text(output.ToString(), "text/plain; version=0.0.4");
    }

    private async Task<string> CollectDatabaseAsync(CancellationToken cancellation)
    {
        await using var command = database.CreateCommand("""
            SELECT
                (SELECT count(*) FROM pg_catalog.pg_stat_activity
                    WHERE datname = current_database() AND backend_type = 'client backend'),
                ready, oldest_seconds, errors, mail_success, mail_failure
            FROM platform.api_queue_metrics()
            """);
        long connections, queued, failed, emailSuccess, emailFailure;
        double oldest;
        await using (var row = await command.ExecuteReaderAsync(cancellation))
        {
            await row.ReadAsync(cancellation);
            connections = row.GetInt64(0);
            queued = row.GetInt64(1);
            oldest = row.GetDouble(2);
            failed = row.GetInt64(3);
            emailSuccess = row.GetInt64(4);
            emailFailure = row.GetInt64(5);
        }
        var webhooks = await billing.WebhookCountsAsync(database, cancellation);
        return FormattableString.Invariant($$"""
            netflix_database_connections {{connections}}
            netflix_job_queue_ready {{queued}}
            netflix_job_queue_oldest_seconds {{oldest}}
            netflix_jobs_with_errors {{failed}}
            # TYPE netflix_email_deliveries_total counter
            netflix_email_deliveries_total{outcome="success"} {{emailSuccess}}
            netflix_email_deliveries_total{outcome="failure"} {{emailFailure}}
            netflix_payment_webhooks_last_24h{outcome="received"} {{webhooks.Received}}
            netflix_payment_webhooks_last_24h{outcome="failed"} {{webhooks.Failed}}

            """);
    }
}
