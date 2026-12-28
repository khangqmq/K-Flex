using Npgsql;

namespace Netflix.Modules.Identity;

public sealed record AccountCredentials(Guid Id, string PasswordHash, string Role);
public sealed record AuthenticatedAccount(Guid Id, string Role, bool EmailVerified);
public sealed record RefreshedSession(Guid AccountId, string Role, DateTime ExpiresAt, bool RememberMe);

public sealed class IdentityStore(NpgsqlDataSource database)
{
    public async Task<string?> LockPasswordHashAsync(NpgsqlTransaction transaction, Guid id,
        CancellationToken cancellation)
    {
        await using var command = new NpgsqlCommand("""
            SELECT password_hash FROM identity.accounts WHERE id = $1 AND deletion_requested_at IS NULL FOR UPDATE
            """, transaction.Connection, transaction);
        command.Parameters.AddWithValue(id);
        return await command.ExecuteScalarAsync(cancellation) as string;
    }

    public async Task DeleteAccountAsync(NpgsqlTransaction transaction, Guid id, CancellationToken cancellation)
    {
        await using var command = new NpgsqlCommand("SELECT identity.api_delete_account($1)",
            transaction.Connection, transaction);
        command.Parameters.AddWithValue(id);
        await command.ExecuteNonQueryAsync(cancellation);
    }

    public async Task<bool> OwnsRefreshTokenAsync(NpgsqlTransaction transaction, Guid id, byte[] tokenHash,
        CancellationToken cancellation)
    {
        await using var command = new NpgsqlCommand("""
            SELECT 1 FROM identity.refresh_tokens t
            JOIN identity.refresh_families f ON f.id = t.family_id
            WHERE f.account_id = $1 AND t.token_hash = $2
            """, transaction.Connection, transaction);
        command.Parameters.AddWithValue(id);
        command.Parameters.AddWithValue(tokenHash);
        return await command.ExecuteScalarAsync(cancellation) is not null;
    }

    public async Task<bool> CreateAccount(string email, string passwordHash, string profileName, string role,
        CancellationToken cancellation)
    {
        // A single statement commits the account, first profile, and verification job together.
        await using var command = database.CreateCommand("""
            WITH account AS (
                INSERT INTO identity.accounts (id, email, normalized_email, password_hash, role)
                VALUES ($1, $2, $3, $4, $5)
                ON CONFLICT (normalized_email) DO NOTHING
                RETURNING id
            ), profile AS (
                INSERT INTO identity.profiles (id, account_id, name)
                SELECT $6, id, $7 FROM account
                RETURNING account_id
            )
            SELECT CASE WHEN $5 = 'viewer' THEN (
                SELECT true FROM platform.api_enqueue_initial_verification(profile.account_id)
            ) ELSE true END
            FROM profile
            """);
        command.Parameters.AddWithValue(Guid.NewGuid());
        command.Parameters.AddWithValue(email);
        command.Parameters.AddWithValue(email.ToUpperInvariant());
        command.Parameters.AddWithValue(passwordHash);
        command.Parameters.AddWithValue(role);
        command.Parameters.AddWithValue(Guid.NewGuid());
        command.Parameters.AddWithValue(profileName);
        return await command.ExecuteScalarAsync(cancellation) is true;
    }

    public async Task<AccountCredentials?> FindCredentials(string email, CancellationToken cancellation)
    {
        await using var command = database.CreateCommand("""
            SELECT id, password_hash, role FROM identity.accounts
            WHERE normalized_email = $1 AND deletion_requested_at IS NULL
            """);
        command.Parameters.AddWithValue(email.ToUpperInvariant());
        await using var reader = await command.ExecuteReaderAsync(cancellation);
        return await reader.ReadAsync(cancellation) ? new(reader.GetGuid(0), reader.GetString(1), reader.GetString(2)) : null;
    }

    public async Task<bool> OpenSession(Guid accountId, string expectedPasswordHash, byte[] refreshHash, byte[] accessHash,
        TimeSpan sessionLifetime, TimeSpan accessLifetime, bool rememberMe, CancellationToken cancellation)
    {
        await using var command = database.CreateCommand("""
            WITH family AS (
                INSERT INTO identity.refresh_families (id, account_id, expires_at, remember_me)
                SELECT $1, a.id, now() + $3, $9 FROM identity.accounts a
                WHERE a.id = $2 AND a.deletion_requested_at IS NULL AND a.password_hash = $8
                FOR KEY SHARE OF a
                RETURNING id
            ), refresh_token AS (
                INSERT INTO identity.refresh_tokens (id, family_id, token_hash)
                SELECT $4, id, $5 FROM family
                RETURNING family_id
            )
            INSERT INTO identity.access_tokens (token_hash, family_id, expires_at)
            SELECT $6, family_id, now() + $7 FROM refresh_token
            """);
        command.Parameters.AddWithValue(Guid.NewGuid());
        command.Parameters.AddWithValue(accountId);
        command.Parameters.AddWithValue(sessionLifetime);
        command.Parameters.AddWithValue(Guid.NewGuid());
        command.Parameters.AddWithValue(refreshHash);
        command.Parameters.AddWithValue(accessHash);
        command.Parameters.AddWithValue(accessLifetime);
        command.Parameters.AddWithValue(expectedPasswordHash);
        command.Parameters.AddWithValue(rememberMe);
        return await command.ExecuteNonQueryAsync(cancellation) == 1;
    }

    public async Task<RefreshedSession?> RefreshSession(byte[] refreshHash, byte[] replacementHash, byte[] accessHash,
        TimeSpan lifetime, CancellationToken cancellation)
    {
        await using var connection = await database.OpenConnectionAsync(cancellation);
        await using var transaction = await connection.BeginTransactionAsync(cancellation);
        // Lock the account before the family, as in password reset and account deletion.
        await using (var gate = new NpgsqlCommand("""
            SELECT a.id FROM identity.refresh_tokens t
            JOIN identity.refresh_families f ON f.id = t.family_id
            JOIN identity.accounts a ON a.id = f.account_id
            WHERE t.token_hash = $1 AND a.deletion_requested_at IS NULL
            FOR UPDATE OF a
            """, connection, transaction))
        {
            gate.Parameters.AddWithValue(refreshHash);
            if (await gate.ExecuteScalarAsync(cancellation) is null)
                return null;
        }

        RefreshedSession session;
        Guid familyId;
        bool alreadyUsed;
        // A fresh snapshot sees rotation committed while waiting for the account lock.
        await using (var lookup = new NpgsqlCommand("""
                SELECT a.id, a.role, f.expires_at, f.remember_me, f.id, t.used_at IS NOT NULL
                FROM identity.refresh_tokens t
                JOIN identity.refresh_families f ON f.id = t.family_id
                JOIN identity.accounts a ON a.id = f.account_id
                WHERE t.token_hash = $1 AND f.revoked_at IS NULL
                    AND f.expires_at > now() AND a.deletion_requested_at IS NULL
                    AND (a.password_changed_at IS NULL OR f.created_at >= a.password_changed_at)
                FOR UPDATE OF f
                """, connection, transaction))
        {
            lookup.Parameters.AddWithValue(refreshHash);
            await using var reader = await lookup.ExecuteReaderAsync(cancellation);
            if (!await reader.ReadAsync(cancellation))
                return null;
            session = new(reader.GetGuid(0), reader.GetString(1), reader.GetDateTime(2), reader.GetBoolean(3));
            familyId = reader.GetGuid(4);
            alreadyUsed = reader.GetBoolean(5);
        }

        if (alreadyUsed)
        {
            await using var revoke = new NpgsqlCommand("""
                WITH revoked AS (
                    UPDATE identity.refresh_families SET revoked_at = now() WHERE id = $1
                    RETURNING id, account_id
                )
                INSERT INTO identity.audit_log (id, account_id, event_type, details)
                SELECT $2, account_id, 'refresh_token_reuse', jsonb_build_object('familyId', id)
                FROM revoked
                """, connection, transaction);
            revoke.Parameters.AddWithValue(familyId);
            revoke.Parameters.AddWithValue(Guid.NewGuid());
            await revoke.ExecuteNonQueryAsync(cancellation);
            await transaction.CommitAsync(cancellation);
            return null;
        }

        await using (var consume = new NpgsqlCommand("""
            UPDATE identity.refresh_tokens SET used_at = now() WHERE token_hash = $1
            """, connection, transaction))
        {
            consume.Parameters.AddWithValue(refreshHash);
            await consume.ExecuteNonQueryAsync(cancellation);
        }
        await using var issue = new NpgsqlCommand("""
            WITH expired_access AS (
                DELETE FROM identity.access_tokens
                WHERE token_hash IN (
                    SELECT token_hash FROM identity.access_tokens
                    WHERE expires_at <= now() ORDER BY expires_at LIMIT 100 FOR UPDATE SKIP LOCKED
                )
            ), refresh AS (
                INSERT INTO identity.refresh_tokens (id, family_id, token_hash)
                VALUES ($1, $2, $3) RETURNING family_id
            )
            INSERT INTO identity.access_tokens (token_hash, family_id, expires_at)
            SELECT $4, family_id, now() + $5 FROM refresh
            """, connection, transaction);
        issue.Parameters.AddWithValue(Guid.NewGuid());
        issue.Parameters.AddWithValue(familyId);
        issue.Parameters.AddWithValue(replacementHash);
        issue.Parameters.AddWithValue(accessHash);
        issue.Parameters.AddWithValue(lifetime);
        await issue.ExecuteNonQueryAsync(cancellation);
        await transaction.CommitAsync(cancellation);
        return session;
    }

    public async Task RevokeSession(byte[] refreshHash, CancellationToken cancellation)
    {
        await using var command = database.CreateCommand("""
            UPDATE identity.refresh_families f SET revoked_at = now()
            FROM identity.refresh_tokens t
            WHERE t.token_hash = $1 AND f.id = t.family_id AND f.revoked_at IS NULL
            """);
        command.Parameters.AddWithValue(refreshHash);
        await command.ExecuteNonQueryAsync(cancellation);
    }

    public async Task<bool> RevokeAllSessions(Guid accountId, byte[] accessHash, CancellationToken cancellation)
    {
        await using var connection = await database.OpenConnectionAsync(cancellation);
        await using var transaction = await connection.BeginTransactionAsync(cancellation);
        if (await LockPasswordHashAsync(transaction, accountId, cancellation) is null)
            return false;

        await using var command = new NpgsqlCommand("""
            WITH authorized AS MATERIALIZED (
                SELECT 1 FROM identity.access_tokens t
                JOIN identity.refresh_families f ON f.id = t.family_id
                WHERE t.token_hash = $2 AND t.expires_at > now() AND f.account_id = $1
                    AND f.revoked_at IS NULL AND f.expires_at > now()
                FOR UPDATE OF f
            )
            UPDATE identity.refresh_families SET revoked_at = now()
            WHERE account_id = $1 AND revoked_at IS NULL AND EXISTS (SELECT 1 FROM authorized)
            """, connection, transaction);
        command.Parameters.AddWithValue(accountId);
        command.Parameters.AddWithValue(accessHash);
        var revoked = await command.ExecuteNonQueryAsync(cancellation);
        await transaction.CommitAsync(cancellation);
        return revoked > 0;
    }

    public async Task<AuthenticatedAccount?> Authenticate(byte[] accessHash, CancellationToken cancellation)
    {
        await using var command = database.CreateCommand("""
            SELECT a.id, a.role, a.email_verified_at IS NOT NULL
            FROM identity.access_tokens t
            JOIN identity.refresh_families f ON f.id = t.family_id
            JOIN identity.accounts a ON a.id = f.account_id
            WHERE t.token_hash = $1 AND t.expires_at > now()
                AND f.expires_at > now() AND f.revoked_at IS NULL AND a.deletion_requested_at IS NULL
            """);
        command.Parameters.AddWithValue(accessHash);
        await using var reader = await command.ExecuteReaderAsync(cancellation);
        return await reader.ReadAsync(cancellation) ? new(reader.GetGuid(0), reader.GetString(1), reader.GetBoolean(2)) : null;
    }
}
