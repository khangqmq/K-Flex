using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using StackExchange.Redis;

namespace Netflix.Api;

internal sealed class CatalogCache(IConnectionMultiplexer redis, OperationalMetrics metrics)
{
    private const string RevisionKey = "catalog:v2:revision";
    private static readonly TimeSpan LeaseLifetime = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(12);
    private readonly ConcurrentDictionary<string, Lazy<Task<object?>>> inFlight = new();

    public async Task<T> GetAsync<T>(string key, Func<CancellationToken, Task<T>> load, CancellationToken cancellation)
    {
        var cache = redis.GetDatabase();
        string? cacheKey = null;
        try
        {
            if (redis.IsConnected)
            {
                var revision = await cache.StringGetAsync(RevisionKey);
                cacheKey = $"catalog:v2:{revision.ToString()}:{key}";
                var cached = await Read<T>(cache, cacheKey);
                if (cached.Found)
                {
                    metrics.CacheHit();
                    return cached.Value;
                }
            }
        }
        catch (Exception error) when (error is RedisException or RedisTimeoutException)
        {
            cacheKey = null;
        }
        metrics.CacheMiss();
        // The caller can stop waiting without canceling the fill needed by everyone else.
        var flightKey = cacheKey ?? $"fallback:{key}";
        var flight = inFlight.GetOrAdd(flightKey, _key => new Lazy<Task<object?>>(async () =>
        {
            try
            {
                return cacheKey is null ? await Load(load) : await Fill(cache, cacheKey, load);
            }
            finally
            {
                inFlight.TryRemove(flightKey, out _);
            }
        }));
        return (T)(await flight.Value.WaitAsync(cancellation))!;
    }

    private async Task<T> Fill<T>(IDatabase cache, string cacheKey, Func<CancellationToken, Task<T>> load)
    {
        var leaseKey = $"catalog:fill:{cacheKey}";
        var owner = Guid.NewGuid().ToString("N");
        var started = Stopwatch.GetTimestamp();
        try
        {
            while (Stopwatch.GetElapsedTime(started) < WaitLimit)
            {
                var cached = await Read<T>(cache, cacheKey);
                if (cached.Found)
                    return cached.Value;
                if (await cache.StringSetAsync(leaseKey, owner, LeaseLifetime, when: When.NotExists))
                    return await Publish(cache, cacheKey, leaseKey, owner, load);
                await Task.Delay(Random.Shared.Next(35, 81));
            }
        }
        catch (Exception error) when (error is RedisException or RedisTimeoutException)
        {
            return await Load(load);
        }
        throw new CatalogCacheBusyException();
    }

    private async Task<T> Publish<T>(IDatabase cache, string cacheKey, string leaseKey, string owner,
        Func<CancellationToken, Task<T>> load)
    {
        string payload = "";
        int seconds = 0;
        try
        {
            // The previous owner may have filled the key between the miss and this lease acquisition.
            var cached = await Read<T>(cache, cacheKey);
            if (cached.Found)
                return cached.Value;
            var result = await Load(load);
            payload = JsonSerializer.Serialize(result);
            seconds = result is null ? Random.Shared.Next(8, 13) : Random.Shared.Next(45, 61);
            return result;
        }
        finally
        {
            try
            {
                await cache.ScriptEvaluateAsync("""
                    if redis.call('GET', KEYS[1]) ~= ARGV[1] then return 0 end
                    if ARGV[2] ~= '' then redis.call('SET', KEYS[2], ARGV[2], 'EX', ARGV[3]) end
                    return redis.call('DEL', KEYS[1])
                    """, [leaseKey, cacheKey], [owner, payload, seconds]);
            }
            catch (Exception error) when (error is RedisException or RedisTimeoutException)
            {
                // The database result is still usable and the lease expires on its own.
            }
        }
    }

    private async Task<T> Load<T>(Func<CancellationToken, Task<T>> load)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        metrics.CacheLoad();
        return await load(timeout.Token);
    }

    private static async Task<(bool Found, T Value)> Read<T>(IDatabase cache, string cacheKey)
    {
        var value = await cache.StringGetAsync(cacheKey);
        if (value.HasValue)
        {
            try
            {
                return (true, JsonSerializer.Deserialize<T>(value.ToString())!);
            }
            catch (JsonException)
            {
                // An unreadable cache entry is rebuilt under the same lease as an empty entry.
            }
        }
        return (false, default!);
    }

    public async Task InvalidateAsync()
    {
        if (!redis.IsConnected)
            return;
        try
        {
            // Old in-flight reads can only populate the previous revision.
            await redis.GetDatabase().StringSetAsync(RevisionKey, Guid.NewGuid().ToString("N"));
        }
        catch (Exception error) when (error is RedisException or RedisTimeoutException)
        {
            // Existing entries age out on their normal TTL if Redis is unavailable.
        }
    }
}

internal sealed class CatalogCacheBusyException : Exception { }
