using System.Security.Cryptography;
using System.Text;
using Npgsql;

namespace Netflix.Modules.Identity;

public sealed class AccountEmailStore(NpgsqlDataSource database)
{
    public const string Verify = "verify_email";
    public const string Reset = "reset_password";

    public async Task EnqueueVerification(Guid accountId, CancellationToken cancellation)
    {
        await using var command = database.CreateCommand("""
            SELECT platform.api_enqueue_job($1, 'identity.verify_email', jsonb_build_object('accountId', a.id), $1::text, 24)
            FROM identity.accounts a
            WHERE a.id = $2 AND a.deletion_requested_at IS NULL AND a.email_verified_at IS NULL
            """);
        command.Parameters.AddWithValue(Guid.NewGuid());
        command.Parameters.AddWithValue(accountId);
        await command.ExecuteNonQueryAsync(cancellation);
    }

    public async Task EnqueueReset(string email, CancellationToken cancellation)
    {
        var normalizedEmail = email.ToUpperInvariant();
        // Both cases do a lookup and enqueue through the same statement without persisting the submitted address.
        await using var command = database.CreateCommand("""
            SELECT platform.api_enqueue_job($1, 'identity.reset_password', jsonb_build_object('emailKey', $3::text, 'accountId', (
                SELECT id FROM identity.accounts WHERE normalized_email = $2 AND deletion_requested_at IS NULL
            )), $1::text, 24)
            """);
        command.Parameters.AddWithValue(Guid.NewGuid());
        command.Parameters.AddWithValue(normalizedEmail);
        command.Parameters.AddWithValue(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalizedEmail))));
        await command.ExecuteNonQueryAsync(cancellation);
    }

    public async Task<bool> Consume(byte[] tokenHash, string purpose, string? newPasswordHash, CancellationToken cancellation)
    {
        await using var connection = await database.OpenConnectionAsync(cancellation);
        await using var transaction = await connection.BeginTransactionAsync(cancellation);
        // All consumers and the issuing worker serialize on the account before touching its tokens.
        await using var gate = new NpgsqlCommand("""
            SELECT a.id
            FROM identity.accounts a
            JOIN identity.email_tokens t ON t.account_id = a.id
            WHERE t.token_hash = $1 AND t.purpose = $2 AND t.used_at IS NULL AND t.expires_at > clock_timestamp()
                AND a.deletion_requested_at IS NULL AND ($2 <> 'verify_email' OR a.email_verified_at IS NULL)
            FOR UPDATE OF a
            """, connection, transaction);
        gate.Parameters.AddWithValue(tokenHash);
        gate.Parameters.AddWithValue(purpose);
        if (await gate.ExecuteScalarAsync(cancellation) is not Guid accountId)
            return false;

        await using var consume = new NpgsqlCommand("""
            UPDATE identity.email_tokens SET used_at = clock_timestamp()
            WHERE account_id = $1 AND purpose = $2 AND used_at IS NULL AND EXISTS (
                SELECT 1 FROM identity.email_tokens
                WHERE token_hash = $3 AND used_at IS NULL AND expires_at > clock_timestamp()
            )
            """, connection, transaction);
        consume.Parameters.AddWithValue(accountId);
        consume.Parameters.AddWithValue(purpose);
        consume.Parameters.AddWithValue(tokenHash);
        if (await consume.ExecuteNonQueryAsync(cancellation) == 0)
            return false;

        await using var complete = new NpgsqlCommand(newPasswordHash is null ? """
            UPDATE identity.accounts SET email_verified_at = clock_timestamp() WHERE id = $1
            """ : """
            WITH password_change AS (
                UPDATE identity.accounts SET password_hash = $2, password_changed_at = clock_timestamp() WHERE id = $1
            ), revoked AS (
                UPDATE identity.refresh_families SET revoked_at = clock_timestamp()
                WHERE account_id = $1 AND revoked_at IS NULL
            )
            INSERT INTO identity.audit_log (id, account_id, event_type)
            SELECT gen_random_uuid(), $1, 'password_reset' FROM platform.api_obsolete_password_reset_jobs($1)
            """, connection, transaction);
        complete.Parameters.AddWithValue(accountId);
        if (newPasswordHash is not null)
            complete.Parameters.AddWithValue(newPasswordHash);
        await complete.ExecuteNonQueryAsync(cancellation);
        await transaction.CommitAsync(cancellation);
        return true;
    }
}
