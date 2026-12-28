using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace Netflix.Modules.Activity;

public sealed record ActivityCursor(DateTimeOffset At, Guid MovieId);
public sealed record MovieActivity(Guid MovieId, DateTimeOffset At, long? PositionMs);
public sealed record MovieRecommendation(Guid Id, string Title, short? ReleaseYear, string? PosterPath, string Reason);

public sealed class ActivityStore(NpgsqlDataSource database)
{
    private static readonly JsonSerializerOptions ProgressJson = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    private const string ProgressColumns = """
        profile_id uuid, movie_id uuid, epoch bigint, sequence bigint,
        position_ms bigint, completed boolean, reported_at timestamptz
        """;

    public async Task<List<MovieActivity>> List(NpgsqlTransaction transaction, Guid profileId, bool watching,
        ActivityCursor? after, int limit, ProgressUpdate[] pending, CancellationToken cancellation)
    {
        await using var command = new NpgsqlCommand { Connection = transaction.Connection, Transaction = transaction };
        command.Parameters.AddWithValue(profileId);
        command.Parameters.AddWithValue(limit);
        var projection = watching && pending.Length > 0 ? PendingProgress(command, pending) : "";
        var table = projection.Length > 0 ? "combined_progress" : watching ? "activity.progress" : "activity.my_list";
        var at = watching ? "reported_at" : "added_at";
        var position = watching ? "position_ms" : "NULL::bigint";
        var unfinished = watching ? "AND completed_at IS NULL AND position_ms > 0" : "";
        var cursor = "";
        if (after is not null)
        {
            var index = command.Parameters.Count + 1;
            cursor = $"AND ({at}, movie_id) < (${index}, ${index + 1})";
            command.Parameters.AddWithValue(after.At);
            command.Parameters.AddWithValue(after.MovieId);
        }
        command.CommandText = $"""
            {projection}
            SELECT movie_id, {at}, {position}
            FROM {table}
            WHERE profile_id = $1 {unfinished} {cursor}
            ORDER BY {at} DESC, movie_id DESC
            LIMIT $2
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellation);
        var rows = new List<MovieActivity>();
        while (await reader.ReadAsync(cancellation))
            rows.Add(new(reader.GetGuid(0), reader.GetFieldValue<DateTimeOffset>(1),
                reader.IsDBNull(2) ? null : reader.GetInt64(2)));
        return rows;
    }

    public async Task<List<MovieRecommendation>> Recommendations(NpgsqlTransaction transaction, Guid profileId,
        ProgressUpdate[] pending, CancellationToken cancellation)
    {
        await using var command = new NpgsqlCommand { Connection = transaction.Connection, Transaction = transaction, CommandTimeout = 2 };
        command.Parameters.AddWithValue(profileId);
        command.Parameters.AddWithValue(8);
        command.CommandText = PendingProgress(command, pending) + """
            SELECT id, title, release_year, poster_path, reason
            FROM catalog.api_recommend_movies(
                ARRAY(SELECT movie_id FROM combined_progress
                    WHERE position_ms > 0 OR completed_at IS NOT NULL
                    ORDER BY reported_at DESC, movie_id LIMIT 5),
                ARRAY(SELECT movie_id FROM combined_progress WHERE completed_at IS NOT NULL
                    UNION SELECT movie_id FROM activity.my_list WHERE profile_id = $1),
                $2
            ) WITH ORDINALITY ORDER BY ordinality
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellation);
        var movies = new List<MovieRecommendation>();
        while (await reader.ReadAsync(cancellation))
            movies.Add(new(reader.GetGuid(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetInt16(2),
                reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetString(4)));
        return movies;
    }

    private static string PendingProgress(NpgsqlCommand command, ProgressUpdate[] pending)
    {
        command.Parameters.AddWithValue(NpgsqlDbType.Jsonb, JsonSerializer.Serialize(pending, ProgressJson));
        return $"""
            WITH newer AS MATERIALIZED (
                SELECT b.* FROM jsonb_to_recordset($3) AS b({ProgressColumns})
                LEFT JOIN activity.progress p ON p.profile_id = b.profile_id AND p.movie_id = b.movie_id
                WHERE p.profile_id IS NULL OR (p.playback_epoch, p.report_seq) < (b.epoch, b.sequence)
            ), combined_progress AS (
                SELECT profile_id, movie_id, reported_at, position_ms, completed_at FROM activity.progress p
                WHERE profile_id = $1 AND NOT EXISTS (SELECT 1 FROM newer n WHERE n.movie_id = p.movie_id)
                UNION ALL
                SELECT profile_id, movie_id, reported_at, position_ms, CASE WHEN completed THEN reported_at END
                FROM newer
            )
            """;
    }

    public async Task<long> ResumePosition(Guid profileId, Guid movieId, ProgressUpdate? pending,
        CancellationToken cancellation)
    {
        await using var command = database.CreateCommand("""
            SELECT position_ms, playback_epoch, report_seq, completed_at IS NOT NULL
            FROM activity.progress WHERE profile_id = $1 AND movie_id = $2
            """);
        command.Parameters.AddWithValue(profileId);
        command.Parameters.AddWithValue(movieId);
        await using var reader = await command.ExecuteReaderAsync(cancellation);
        var exists = await reader.ReadAsync(cancellation);
        if (pending is not null && (!exists || (pending.Epoch, pending.Sequence)
            .CompareTo((reader.GetInt64(1), reader.GetInt64(2))) > 0))
            return pending.Completed ? 0 : pending.PositionMs;
        return exists && !reader.GetBoolean(3) ? reader.GetInt64(0) : 0;
    }

    public async Task FlushProgress(ProgressUpdate[] batch, CancellationToken cancellation)
    {
        // Keep the referenced rows locked until the batch commits, also when profile deletion races a flush.
        await using var command = database.CreateCommand($"""
            WITH reports AS MATERIALIZED (
                SELECT * FROM jsonb_to_recordset($1) AS b({ProgressColumns})
            ), profiles AS MATERIALIZED (
                SELECT id FROM identity.api_lock_progress_profiles(ARRAY(SELECT DISTINCT profile_id FROM reports))
            ), movies AS MATERIALIZED (
                SELECT id FROM catalog.api_lock_progress_movies(ARRAY(SELECT DISTINCT movie_id FROM reports))
            )
            INSERT INTO activity.progress (profile_id, movie_id, playback_epoch, report_seq, position_ms,
                reported_at, completed_at)
            SELECT r.profile_id, r.movie_id, r.epoch, r.sequence, r.position_ms, r.reported_at,
                CASE WHEN r.completed THEN r.reported_at END
            FROM reports r JOIN profiles p ON p.id = r.profile_id JOIN movies m ON m.id = r.movie_id
            ORDER BY r.profile_id, r.movie_id
            ON CONFLICT (profile_id, movie_id) DO UPDATE SET
                playback_epoch = excluded.playback_epoch, report_seq = excluded.report_seq,
                position_ms = excluded.position_ms, reported_at = excluded.reported_at, completed_at = excluded.completed_at
            WHERE (activity.progress.playback_epoch, activity.progress.report_seq) <
                  (excluded.playback_epoch, excluded.report_seq)
            """);
        command.Parameters.AddWithValue(NpgsqlDbType.Jsonb, JsonSerializer.Serialize(batch, ProgressJson));
        await command.ExecuteNonQueryAsync(cancellation);
    }

    public async Task Save(NpgsqlTransaction transaction, Guid profileId, Guid movieId, bool add,
        CancellationToken cancellation)
    {
        var sql = add
            ? "INSERT INTO activity.my_list (profile_id, movie_id) VALUES ($1, $2) ON CONFLICT DO NOTHING"
            : "DELETE FROM activity.my_list WHERE profile_id = $1 AND movie_id = $2";
        await using var command = new NpgsqlCommand(sql, transaction.Connection, transaction);
        command.Parameters.AddWithValue(profileId);
        command.Parameters.AddWithValue(movieId);
        await command.ExecuteNonQueryAsync(cancellation);
    }

    public async Task DeleteProfileData(NpgsqlTransaction transaction, Guid profileId, CancellationToken cancellation)
    {
        await using var batch = new NpgsqlBatch(transaction.Connection, transaction);
        foreach (var sql in new[]
        {
            "DELETE FROM activity.my_list WHERE profile_id = $1",
            "DELETE FROM activity.progress WHERE profile_id = $1"
        })
        {
            var command = new NpgsqlBatchCommand(sql);
            command.Parameters.AddWithValue(profileId);
            batch.BatchCommands.Add(command);
        }
        await batch.ExecuteNonQueryAsync(cancellation);
    }
}
