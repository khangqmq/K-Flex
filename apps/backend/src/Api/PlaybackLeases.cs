using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Netflix.Modules.Activity;
using Netflix.Modules.Identity;
using Netflix.Modules.Playback;
using StackExchange.Redis;

namespace Netflix.Api;

internal sealed record PlaybackLease(Guid Account, Guid Device, Guid Profile, Guid Movie, string MasterKey,
    long Epoch,
    [property: JsonNumberHandling(JsonNumberHandling.WriteAsString | JsonNumberHandling.AllowReadingFromString)] long DurationMs)
{
    public string BufferEpoch => Epoch.ToString("X16", CultureInfo.InvariantCulture);
}

internal sealed class PlaybackLeases(IConnectionMultiplexer redis)
{
    private const string Active = "playback:active";
    private IDatabase Database => redis.GetDatabase();

    public async Task<bool> Open(string token, PlaybackLease lease, DateTimeOffset paidThrough)
    {
        var id = TokenId(token)!;
        var (now, deadline) = Deadline(paidThrough);
        return (int)await Database.ScriptEvaluateAsync("""
            redis.call('ZREMRANGEBYSCORE', KEYS[1], '-inf', ARGV[1])
            redis.call('ZREMRANGEBYSCORE', KEYS[4], '-inf', ARGV[1])
            if tonumber(ARGV[2]) <= tonumber(ARGV[1]) then return 0 end
            local old = redis.call('GET', KEYS[2])
            if not old and redis.call('ZCARD', KEYS[1]) >= 2 then return 0 end
            if old then redis.call('ZREM', KEYS[4], old) end
            redis.call('SET', KEYS[2], ARGV[3], 'PXAT', ARGV[2])
            redis.call('SET', KEYS[3], ARGV[4], 'PXAT', ARGV[2])
            redis.call('ZADD', KEYS[1], ARGV[2], ARGV[5])
            redis.call('PEXPIRE', KEYS[1], 90000)
            redis.call('ZADD', KEYS[4], ARGV[2], ARGV[3])
            return 1
            """, [AccountKey(lease.Account), DeviceKey(lease), SessionKey(id), Active],
            [now, deadline, id, JsonSerializer.Serialize(lease), lease.Device.ToString("N")]) == 1;
    }

    public async Task<PlaybackLease?> Find(string token)
    {
        if (TokenId(token) is not { } id)
            return null;
        var record = await Database.StringGetAsync(SessionKey(id));
        if (record.IsNull || JsonSerializer.Deserialize<PlaybackLease>(record.ToString()) is not { } lease)
            return null;
        return await Database.StringGetAsync(DeviceKey(lease)) == (RedisValue)id ? lease : null;
    }

    public async Task<int> Report(string token, PlaybackReporter reporter, long sequence, long position, bool completed)
    {
        if (TokenId(token) is not { } id)
            return 404;
        var (now, deadline) = Deadline(reporter.PaidThrough ?? DateTimeOffset.UnixEpoch);
        return (int)await Database.ScriptEvaluateAsync(ProgressBuffer.EnqueueScript + "\n" + """
            local value = redis.call('GET', KEYS[2])
            if not value then return 404 end
            local lease = cjson.decode(value)
            if lease.Account ~= ARGV[4] or not string.find(ARGV[5], lease.Profile, 1, true) then return 404 end
            local device = string.gsub(lease.Device, '-', '')
            local deviceKey = KEYS[1] .. ':' .. device
            if redis.call('GET', deviceKey) ~= ARGV[3] then return 404 end
            if tonumber(ARGV[2]) <= tonumber(ARGV[1]) then
                redis.call('DEL', deviceKey, KEYS[2])
                redis.call('ZREM', KEYS[1], device)
                redis.call('ZREM', KEYS[3], ARGV[3])
                return 403
            end
            local current = redis.call('PEXPIRETIME', KEYS[2])
            local deadline = tonumber(ARGV[2])
            if current > deadline or deadline - current >= 1000 then
                redis.call('PEXPIREAT', deviceKey, ARGV[2])
                redis.call('PEXPIREAT', KEYS[2], ARGV[2])
                redis.call('ZADD', KEYS[1], ARGV[2], device)
                redis.call('PEXPIRE', KEYS[1], 90000)
                redis.call('ZADD', KEYS[3], ARGV[2], ARGV[3])
            end
            local profile = string.gsub(lease.Profile, '-', '')
            local movie = string.gsub(lease.Movie, '-', '')
            local position = ARGV[7]
            local duration = lease.DurationMs
            if #position > #duration or (#position == #duration and position > duration) then position = duration end
            local completed = ARGV[8] == '1' and tonumber(position) >= tonumber(duration) * 0.9 and '1' or '0'
            bufferProgress(KEYS[4], ARGV[9], profile, movie, lease.BufferEpoch .. ARGV[6], position, completed)
            return 204
            """, [AccountKey(reporter.AccountId), SessionKey(id), Active, ProgressBuffer.Pending],
            [now, deadline, id, reporter.AccountId.ToString(), string.Join(',', reporter.Profiles),
                sequence.ToString("X16", CultureInfo.InvariantCulture), position, completed ? 1 : 0, ProgressBuffer.ProfilePrefix]);
    }

    public async Task Close(string token, PlaybackLease lease)
    {
        var id = TokenId(token)!;
        await Database.ScriptEvaluateAsync("""
            if redis.call('GET', KEYS[2]) == ARGV[1] then
                redis.call('DEL', KEYS[2])
                redis.call('ZREM', KEYS[1], ARGV[2])
            end
            redis.call('DEL', KEYS[3])
            redis.call('ZREM', KEYS[4], ARGV[1])
            return 1
            """, [AccountKey(lease.Account), DeviceKey(lease), SessionKey(id), Active],
            [id, lease.Device.ToString("N")]);
    }

    public async Task<long> Count()
    {
        return (long)await Database.ScriptEvaluateAsync("""
            redis.call('ZREMRANGEBYSCORE', KEYS[1], '-inf', ARGV[1])
            return redis.call('ZCARD', KEYS[1])
            """, [Active], [DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()]);
    }

    private static (long Now, long Deadline) Deadline(DateTimeOffset paidThrough)
    {
        var now = DateTimeOffset.UtcNow;
        return (now.ToUnixTimeMilliseconds(), Math.Min(now.AddSeconds(45).ToUnixTimeMilliseconds(),
            paidThrough.ToUnixTimeMilliseconds()));
    }

    private static string? TokenId(string token) => AccountToken.Hash(token) is { } digest ? Convert.ToHexString(digest) : null;
    private static string AccountKey(Guid account) => $"playback:account:{account:N}";
    private static string DeviceKey(PlaybackLease lease) => $"{AccountKey(lease.Account)}:{lease.Device:N}";
    private static string SessionKey(string id) => "playback:session:" + id;
}
