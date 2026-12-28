using Npgsql;

namespace Netflix.Modules.Media;

public sealed record MediaUpload(Guid Id, string SourceKey, long ExpectedBytes, string State, DateTime ExpiresAt,
    string? ErrorCode);

public sealed record EncodeJob(Guid JobId, Guid LeaseToken, Guid AssetId, string SourceKey, long ExpectedBytes, string? ETag)
{
    public string OutputPrefix => MediaStore.OutputPrefix(AssetId, LeaseToken);
}

public sealed class MediaStore(NpgsqlDataSource postgres)
{
    private static readonly TimeSpan LeaseLifetime = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan CleanupGrace = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan CleanupRecheck = TimeSpan.FromMinutes(5);

    public async Task<bool> CreateAsync(Guid movieId, Guid assetId, string key, long bytes, DateTime expiresAt,
        CancellationToken cancellation)
    {
        await using var command = postgres.CreateCommand("""
            INSERT INTO media.assets (id, movie_id, source_key, expected_bytes, upload_expires_at)
            SELECT $1, id, $2, $3, $4 FROM catalog.api_media_movie($5) AS movie(id)
            """);
        command.Parameters.AddWithValue(assetId);
        command.Parameters.AddWithValue(key);
        command.Parameters.AddWithValue(bytes);
        command.Parameters.AddWithValue(expiresAt);
        command.Parameters.AddWithValue(movieId);
        return await command.ExecuteNonQueryAsync(cancellation) == 1;
    }

    public async Task<MediaUpload?> FindAsync(Guid assetId, CancellationToken cancellation)
    {
        await using var command = postgres.CreateCommand("""
            SELECT id, source_key, expected_bytes, state, upload_expires_at, error_code
            FROM media.assets WHERE id = $1
            """);
        command.Parameters.AddWithValue(assetId);
        await using var reader = await command.ExecuteReaderAsync(cancellation);
        return await reader.ReadAsync(cancellation) ? new MediaUpload(reader.GetGuid(0), reader.GetString(1),
            reader.GetInt64(2), reader.GetString(3), reader.GetDateTime(4),
            reader.IsDBNull(5) ? null : reader.GetString(5)) : null;
    }

    public async Task<bool> CompleteAsync(Guid assetId, string etag, CancellationToken cancellation)
    {
        await using var command = postgres.CreateCommand("""
            WITH uploaded AS (
                UPDATE media.assets SET state = 'uploaded', source_etag = $2, updated_at = CURRENT_TIMESTAMP
                WHERE id = $1 AND state = 'pending_upload' AND upload_expires_at > clock_timestamp()
                RETURNING id
            )
            SELECT platform.api_enqueue_media_job(id) FROM uploaded
            """);
        command.Parameters.AddWithValue(assetId);
        command.Parameters.AddWithValue(etag);
        await using var reader = await command.ExecuteReaderAsync(cancellation);
        return await reader.ReadAsync(cancellation);
    }

    public async Task<EncodeJob?> ClaimAsync(CancellationToken cancellation)
    {
        await using var command = postgres.CreateCommand("""
            SELECT job_id, lease_token, asset_id, source_key, expected_bytes, source_etag
            FROM media.api_claim_encode_job($1, $2)
            """);
        command.Parameters.AddWithValue(LeaseLifetime);
        command.Parameters.AddWithValue(CleanupGrace);
        await using var reader = await command.ExecuteReaderAsync(cancellation);
        return await reader.ReadAsync(cancellation) ? new EncodeJob(reader.GetGuid(0), reader.GetGuid(1),
            reader.GetGuid(2), reader.GetString(3), reader.GetInt64(4),
            reader.IsDBNull(5) ? null : reader.GetString(5)) : null;
    }

    public async Task<bool> RenewAsync(EncodeJob job, CancellationToken cancellation)
    {
        await using var command = postgres.CreateCommand("""
            WITH renewed AS MATERIALIZED (
                SELECT platform.api_renew_media_job($1, $2, $3) AS lease_until
                WHERE EXISTS (SELECT FROM media.encode_attempts WHERE lease_token = $2)
            ), tracked AS (
                UPDATE media.encode_attempts SET cleanup_after = renewed.lease_until + $4
                FROM renewed WHERE lease_token = $2 AND renewed.lease_until IS NOT NULL
                RETURNING 1
            )
            SELECT EXISTS (SELECT FROM tracked) FROM renewed
            """);
        command.Parameters.AddWithValue(job.JobId);
        command.Parameters.AddWithValue(job.LeaseToken);
        command.Parameters.AddWithValue(LeaseLifetime);
        command.Parameters.AddWithValue(CleanupGrace);
        return await command.ExecuteScalarAsync(cancellation) is true;
    }

    public async Task<bool> PublishAsync(EncodeJob job, long durationMs, CancellationToken cancellation)
    {
        await using var connection = await postgres.OpenConnectionAsync(cancellation);
        await using var transaction = await connection.BeginTransactionAsync(cancellation);
        await using (var lockMovie = new NpgsqlCommand("""
            SELECT catalog.api_lock_media_movie((SELECT movie_id FROM media.assets WHERE id = $1))
            """, connection, transaction))
        {
            lockMovie.Parameters.AddWithValue(job.AssetId);
            if (await lockMovie.ExecuteScalarAsync(cancellation) is not Guid)
                return false;
        }

        await using var command = new NpgsqlCommand("""
            WITH owned AS MATERIALIZED (
                SELECT platform.api_finish_media_job($1, $2) AS dedup_key
            ), ready AS (
                UPDATE media.assets AS asset SET state = 'ready', master_playlist_key = $3, duration_ms = $4,
                    error_code = NULL, updated_at = CURRENT_TIMESTAMP
                FROM owned WHERE asset.id = owned.dedup_key::uuid AND asset.state = 'processing'
                RETURNING asset.id, asset.movie_id, asset.created_at
            ), activated AS MATERIALIZED (
                SELECT catalog.api_activate_media_asset(movie_id, id, created_at) FROM ready
            )
            DELETE FROM media.encode_attempts
            WHERE lease_token = $2 AND EXISTS (SELECT FROM activated)
            """, connection, transaction);
        command.Parameters.AddWithValue(job.JobId);
        command.Parameters.AddWithValue(job.LeaseToken);
        command.Parameters.AddWithValue(job.OutputPrefix + "master.m3u8");
        command.Parameters.AddWithValue(durationMs);
        var published = await command.ExecuteNonQueryAsync(cancellation) == 1;
        if (published)
            await transaction.CommitAsync(cancellation);
        return published;
    }

    public async Task FailAsync(EncodeJob job, string code, bool retry, CancellationToken cancellation)
    {
        await using var command = postgres.CreateCommand("""
            SELECT media.api_record_encode_failure(dedup_key::uuid, $2, $3, state = 'dead', $5)
            FROM platform.api_fail_media_job($1, $2, $3, $4)
            """);
        command.Parameters.AddWithValue(job.JobId);
        command.Parameters.AddWithValue(job.LeaseToken);
        command.Parameters.AddWithValue(code);
        command.Parameters.AddWithValue(retry);
        command.Parameters.AddWithValue(CleanupGrace);
        await command.ExecuteNonQueryAsync(cancellation);
    }

    public async Task AbandonExpiredUploadsAsync(CancellationToken cancellation)
    {
        await using var command = postgres.CreateCommand("""
            WITH expired AS (
                SELECT id FROM media.assets WHERE state = 'pending_upload' AND upload_expires_at <= CURRENT_TIMESTAMP
                ORDER BY upload_expires_at, id LIMIT 100 FOR UPDATE SKIP LOCKED
            )
            UPDATE media.assets AS asset SET state = 'abandoned', updated_at = CURRENT_TIMESTAMP
            FROM expired WHERE asset.id = expired.id
            """);
        await command.ExecuteNonQueryAsync(cancellation);
    }

    public async Task<(Guid Id, string Key)?> FindAbandonedSourceAsync(CancellationToken cancellation)
    {
        await using var command = postgres.CreateCommand("""
            SELECT id, source_key FROM media.assets WHERE state = 'abandoned' AND source_deleted_at IS NULL
            ORDER BY upload_expires_at, id LIMIT 1
            """);
        await using var reader = await command.ExecuteReaderAsync(cancellation);
        return await reader.ReadAsync(cancellation) ? (reader.GetGuid(0), reader.GetString(1)) : null;
    }

    public async Task ConfirmSourceDeletedAsync(Guid id, CancellationToken cancellation)
    {
        await using var command = postgres.CreateCommand("""
            UPDATE media.assets SET source_deleted_at = CURRENT_TIMESTAMP WHERE id = $1 AND state = 'abandoned'
            """);
        command.Parameters.AddWithValue(id);
        await command.ExecuteNonQueryAsync(cancellation);
    }

    public async Task<(Guid LeaseToken, string Prefix)?> FindExpiredAttemptAsync(CancellationToken cancellation)
    {
        await using var command = postgres.CreateCommand("""
            SELECT lease_token, asset_id FROM media.encode_attempts WHERE cleanup_after <= CURRENT_TIMESTAMP
            ORDER BY cleanup_after, lease_token LIMIT 1
            """);
        await using var reader = await command.ExecuteReaderAsync(cancellation);
        return await reader.ReadAsync(cancellation) ? (reader.GetGuid(0), OutputPrefix(reader.GetGuid(1), reader.GetGuid(0))) : null;
    }

    public async Task RecordAttemptSweepAsync(Guid leaseToken, CancellationToken cancellation)
    {
        await using var command = postgres.CreateCommand("""
            WITH swept_again AS (
                DELETE FROM media.encode_attempts
                WHERE lease_token = $1 AND cleanup_after <= now() AND first_swept_at IS NOT NULL
            )
            UPDATE media.encode_attempts SET first_swept_at = now(), cleanup_after = now() + $2
            WHERE lease_token = $1 AND cleanup_after <= now() AND first_swept_at IS NULL
            """);
        command.Parameters.AddWithValue(leaseToken);
        command.Parameters.AddWithValue(CleanupRecheck);
        await command.ExecuteNonQueryAsync(cancellation);
    }

    internal static string OutputPrefix(Guid assetId, Guid leaseToken) => $"hls/{assetId:N}/{leaseToken:N}/";
}
