using Npgsql;

namespace Netflix.Modules.Identity;

public sealed record ProfileSummary(Guid Id, string Name);

public sealed class ProfileStore(NpgsqlDataSource database)
{
    public async Task<List<ProfileSummary>> List(Guid accountId, NpgsqlTransaction? transaction,
        CancellationToken cancellation)
    {
        const string sql = """
            SELECT id, name FROM identity.profiles WHERE account_id = $1 ORDER BY created_at, id
            """;
        await using var command = transaction is null
            ? database.CreateCommand(sql)
            : new NpgsqlCommand(sql, transaction.Connection, transaction);
        command.Parameters.AddWithValue(accountId);
        await using var reader = await command.ExecuteReaderAsync(cancellation);
        var profiles = new List<ProfileSummary>();
        while (await reader.ReadAsync(cancellation))
            profiles.Add(new(reader.GetGuid(0), reader.GetString(1)));
        return profiles;
    }

    public async Task<bool> LockAccount(NpgsqlTransaction transaction, Guid accountId, CancellationToken cancellation)
    {
        await using var command = new NpgsqlCommand("""
            SELECT 1 FROM identity.accounts WHERE id = $1 AND deletion_requested_at IS NULL FOR UPDATE
            """, transaction.Connection, transaction);
        command.Parameters.AddWithValue(accountId);
        return await command.ExecuteScalarAsync(cancellation) is not null;
    }

    public async Task<bool> LockProfile(NpgsqlTransaction transaction, Guid accountId, Guid profileId,
        bool deleting, CancellationToken cancellation)
    {
        var lockMode = deleting ? "FOR UPDATE" : "FOR KEY SHARE";
        await using var command = new NpgsqlCommand($"""
            SELECT 1 FROM identity.profiles WHERE account_id = $1 AND id = $2 {lockMode}
            """, transaction.Connection, transaction);
        command.Parameters.AddWithValue(accountId);
        command.Parameters.AddWithValue(profileId);
        return await command.ExecuteScalarAsync(cancellation) is not null;
    }

    public async Task<ProfileSummary> Create(NpgsqlTransaction transaction, Guid accountId, string name,
        CancellationToken cancellation)
    {
        var id = Guid.NewGuid();
        await using var command = new NpgsqlCommand("""
            INSERT INTO identity.profiles (id, account_id, name) VALUES ($1, $2, $3)
            """, transaction.Connection, transaction);
        command.Parameters.AddWithValue(id);
        command.Parameters.AddWithValue(accountId);
        command.Parameters.AddWithValue(name);
        await command.ExecuteNonQueryAsync(cancellation);
        return new(id, name);
    }

    public async Task<ProfileSummary?> Rename(Guid accountId, Guid profileId, string name, CancellationToken cancellation)
    {
        await using var command = database.CreateCommand("""
            UPDATE identity.profiles SET name = $3 WHERE account_id = $1 AND id = $2 RETURNING name
            """);
        command.Parameters.AddWithValue(accountId);
        command.Parameters.AddWithValue(profileId);
        command.Parameters.AddWithValue(name);
        return await command.ExecuteScalarAsync(cancellation) is string saved ? new(profileId, saved) : null;
    }

    public async Task Delete(NpgsqlTransaction transaction, Guid accountId, Guid profileId, CancellationToken cancellation)
    {
        await using var command = new NpgsqlCommand("""
            DELETE FROM identity.profiles WHERE account_id = $1 AND id = $2
            """, transaction.Connection, transaction);
        command.Parameters.AddWithValue(accountId);
        command.Parameters.AddWithValue(profileId);
        await command.ExecuteNonQueryAsync(cancellation);
    }
}
