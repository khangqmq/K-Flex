using System.Globalization;
using StackExchange.Redis;

namespace Netflix.Modules.Activity;

public sealed record ProgressUpdate(Guid ProfileId, Guid MovieId, long Epoch, long Sequence, long PositionMs,
    bool Completed, DateTimeOffset ReportedAt);

public sealed record BufferedProgress(ProgressUpdate Update, string Value);

public sealed class ProgressBuffer(IConnectionMultiplexer redis)
{
    public const string Pending = "activity:progress:pending";
    public const string ProfilePrefix = "activity:progress:profile:";
    public const int BatchSize = 1024;
    private IDatabase Database => redis.GetDatabase();

    public const string EnqueueScript = """
        local function bufferProgress(pending, profilePrefix, profile, movie, version, position, completed)
            local key = profilePrefix .. profile
            local old = redis.call('HGET', key, movie)
            if old and string.sub(old, 1, 32) >= version then return end
            local clock = redis.call('TIME')
            local now = clock[1] .. string.format('%03d', math.floor(clock[2] / 1000))
            redis.call('HSET', key, movie, version .. '|' .. position .. '|' .. completed .. '|' .. now)
            if not old then redis.call('ZADD', pending, now, profile .. movie) end
        end
        """;

    public async Task<ProgressUpdate?> ForMovie(Guid profile, Guid movie)
    {
        var value = await Database.HashGetAsync(ProfileKey(profile), movie.ToString("N"));
        return value.IsNull ? null : Parse(profile, movie, value.ToString());
    }

    public async Task<ProgressUpdate[]> ForProfile(Guid profile)
    {
        var entries = await Database.HashGetAllAsync(ProfileKey(profile));
        return entries.Select(entry => Parse(profile, Guid.ParseExact(entry.Name.ToString(), "N"),
            entry.Value.ToString())).ToArray();
    }

    public async Task<BufferedProgress[]> ReadBatch()
    {
        var rows = (RedisResult[])(await Database.ScriptEvaluateAsync("""
            #!lua flags=no-writes
            local result = {}
            for _, member in ipairs(redis.call('ZRANGE', KEYS[1], 0, tonumber(ARGV[2]) - 1)) do
                local key = ARGV[1] .. string.sub(member, 1, 32)
                local value = redis.call('HGET', key, string.sub(member, 33))
                if value then
                    table.insert(result, member)
                    table.insert(result, value)
                end
            end
            return result
            """, [Pending], [ProfilePrefix, BatchSize]))!;
        var batch = new BufferedProgress[rows.Length / 2];
        for (var i = 0; i < batch.Length; i++)
        {
            var member = rows[2 * i].ToString();
            var value = rows[2 * i + 1].ToString();
            batch[i] = new(Parse(Guid.ParseExact(member[..32], "N"), Guid.ParseExact(member[32..], "N"), value), value);
        }
        return batch;
    }

    public Task Acknowledge(BufferedProgress[] batch)
    {
        var args = new RedisValue[1 + 2 * batch.Length];
        args[0] = ProfilePrefix;
        for (var i = 0; i < batch.Length; i++)
        {
            var row = batch[i];
            args[1 + 2 * i] = Member(row.Update.ProfileId, row.Update.MovieId);
            args[2 + 2 * i] = row.Value;
        }
        // A report received during the database write stays pending and moves behind older work.
        return Database.ScriptEvaluateAsync("""
            #!lua flags=allow-oom
            local clock = redis.call('TIME')
            local now = clock[1] .. string.format('%03d', math.floor(clock[2] / 1000))
            for i = 2, #ARGV, 2 do
                local member = ARGV[i]
                local key = ARGV[1] .. string.sub(member, 1, 32)
                local movie = string.sub(member, 33)
                local current = redis.call('HGET', key, movie)
                if current == ARGV[i + 1] then
                    redis.call('HDEL', key, movie)
                    redis.call('ZREM', KEYS[1], member)
                elseif current then
                    redis.call('ZADD', KEYS[1], 'XX', now, member)
                end
            end
            """, [Pending], args);
    }

    private static string ProfileKey(Guid profile) => $"{ProfilePrefix}{profile:N}";
    private static string Member(Guid profile, Guid movie) => $"{profile:N}{movie:N}";

    private static ProgressUpdate Parse(Guid profile, Guid movie, string value)
    {
        var parts = value.Split('|');
        return new(profile, movie,
            long.Parse(parts[0].AsSpan(0, 16), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            long.Parse(parts[0].AsSpan(16), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            long.Parse(parts[1], CultureInfo.InvariantCulture), parts[2] == "1",
            DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(parts[3], CultureInfo.InvariantCulture)));
    }
}
