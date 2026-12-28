using Npgsql;

namespace Netflix.Modules.Playback;

public sealed record PlaybackSource(string Key, long DurationMs, DateTimeOffset PaidThrough, long Epoch);
public sealed record PlaybackReporter(Guid AccountId, string Role, bool EmailVerified, DateTimeOffset? PaidThrough,
    Guid[] Profiles);

public sealed class PlaybackStore(NpgsqlDataSource database)
{
    public async Task<DateTimeOffset?> PaidThrough(Guid account, CancellationToken cancellation)
    {
        await using var command = database.CreateCommand("""
            SELECT paid_through_at FROM billing.api_entitled_through($1)
            WHERE identity.api_account_verified($1)
            """);
        command.Parameters.AddWithValue(account);
        return await command.ExecuteScalarAsync(cancellation) is DateTime date ? new DateTimeOffset(date) : null;
    }

    public async Task<PlaybackSource?> Source(Guid account, Guid profile, Guid movie, CancellationToken cancellation)
    {
        await using var command = database.CreateCommand("""
            SELECT asset.master_playlist_key, asset.duration_ms,
                entitlement.paid_through_at, nextval('playback.session_epoch')
            FROM catalog.api_playback_asset($3) movie
            CROSS JOIN LATERAL media.api_ready_asset(movie.asset_id) asset
            CROSS JOIN billing.api_entitled_through($1) entitlement
            WHERE identity.api_verified_profile($1, $2)
            """);
        command.Parameters.AddWithValue(account);
        command.Parameters.AddWithValue(profile);
        command.Parameters.AddWithValue(movie);
        await using var reader = await command.ExecuteReaderAsync(cancellation);
        return await reader.ReadAsync(cancellation)
            ? new(reader.GetString(0), reader.GetInt64(1), reader.GetFieldValue<DateTimeOffset>(2), reader.GetInt64(3))
            : null;
    }

    public async Task<PlaybackReporter?[]> AuthenticateReporters(byte[][] accessHashes, CancellationToken cancellation)
    {
        await using var command = database.CreateCommand("""
            SELECT a.account_id, a.role, a.email_verified, s.paid_through_at, a.profile_ids, a.ordinality
            FROM identity.api_authenticate_reporters($1) a
            LEFT JOIN LATERAL billing.api_entitled_through(a.account_id) s ON a.email_verified
            """);
        command.Parameters.AddWithValue(accessHashes);
        await using var reader = await command.ExecuteReaderAsync(cancellation);
        var reporters = new PlaybackReporter?[accessHashes.Length];
        while (await reader.ReadAsync(cancellation))
            reporters[reader.GetInt64(5) - 1] = new(reader.GetGuid(0), reader.GetString(1), reader.GetBoolean(2),
                reader.IsDBNull(3) ? null : reader.GetFieldValue<DateTimeOffset>(3), reader.GetFieldValue<Guid[]>(4));
        return reporters;
    }
}
