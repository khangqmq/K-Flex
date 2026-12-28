using Npgsql;
using NpgsqlTypes;

namespace Netflix.Modules.Billing;

public sealed record Subscription(string Provider, string? Reference, string Status, DateTime? PaidThroughAt = null,
    Guid? CheckoutAttempt = null, string? CheckoutSessionId = null, string? Customer = null)
{
    public bool NeedsCancellation => Status != "expired" &&
        (Status != "pending" || Reference is not null || CheckoutSessionId is not null);

    public bool IsPremium(DateTime now) => (Status is "active" or "past_due" or "cancel_at_period_end") &&
        PaidThroughAt > now;

    public Subscription? Apply(ProviderSubscription current, DateTime? verifiedPaidThrough)
    {
        if ((Reference is not null && current.Id != Reference) || Status == "expired")
            return null;

        var paidThrough = PaidThroughAt;
        if (verifiedPaidThrough is not null && (paidThrough is null || paidThrough < verifiedPaidThrough))
            paidThrough = verifiedPaidThrough;

        var status = current.Status switch
        {
            "canceled" or "incomplete_expired" or "unpaid" or "paused" => "expired",
            "active" or "past_due" when current.CancelAtPeriodEnd && paidThrough is not null => "cancel_at_period_end",
            "past_due" => "past_due",
            "active" when paidThrough is not null => "active",
            "active" or "trialing" or "incomplete" when Status == "pending" => "pending",
            _ => null,
        };
        return status is null ? null : this with
        {
            Customer = current.Customer,
            Reference = current.Id,
            PaidThroughAt = paidThrough,
            Status = status,
        };
    }
}

public sealed class SubscriptionStore
{
    private const string SelectSubscription = """
        SELECT provider, provider_subscription_id, status, paid_through_at,
            checkout_attempt, checkout_session_id, provider_customer_id
        FROM billing.subscriptions WHERE account_id = $1
        """;

    public async Task<(long Received, long Failed)> WebhookCountsAsync(NpgsqlDataSource database,
        CancellationToken cancellation)
    {
        await using var command = database.CreateCommand("""
            SELECT count(*) FILTER (WHERE received_at >= now() - interval '24 hours'),
                count(*) FILTER (WHERE outcome IN ('error', 'failed')
                    AND coalesce(processed_at, received_at) >= now() - interval '24 hours')
            FROM billing.payment_events
            """);
        await using var reader = await command.ExecuteReaderAsync(cancellation);
        await reader.ReadAsync(cancellation);
        return (reader.GetInt64(0), reader.GetInt64(1));
    }

    public async Task<Subscription?> LockAsync(NpgsqlTransaction transaction, Guid accountId,
        CancellationToken cancellation)
    {
        await using var command = new NpgsqlCommand(SelectSubscription + " FOR UPDATE", transaction.Connection, transaction);
        return await ReadAsync(command, accountId, cancellation);
    }

    public async Task<Subscription?> FindAsync(NpgsqlDataSource database, Guid accountId, CancellationToken cancellation)
    {
        await using var command = database.CreateCommand(SelectSubscription);
        return await ReadAsync(command, accountId, cancellation);
    }

    private static async Task<Subscription?> ReadAsync(NpgsqlCommand command, Guid accountId, CancellationToken cancellation)
    {
        command.Parameters.AddWithValue(accountId);
        await using var reader = await command.ExecuteReaderAsync(cancellation);
        return await reader.ReadAsync(cancellation)
            ? new(reader.GetString(0), ReadString(1), reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetDateTime(3), reader.IsDBNull(4) ? null : reader.GetGuid(4),
                ReadString(5), ReadString(6))
            : null;

        string? ReadString(int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
    }

    internal async Task<bool> LockAccountAsync(NpgsqlTransaction transaction, Guid accountId,
        bool requireVerifiedEmail, CancellationToken cancellation)
    {
        // Use the same account-first lock order as A8 account deletion.
        await using var command = new NpgsqlCommand("""
            SELECT identity.api_lock_account($1, $2)
            """, transaction.Connection, transaction);
        command.Parameters.AddWithValue(accountId);
        command.Parameters.AddWithValue(requireVerifiedEmail);
        return await command.ExecuteScalarAsync(cancellation) is true;
    }

    internal async Task<Guid?> FindAccountAsync(NpgsqlTransaction transaction, string reference, CancellationToken cancellation)
    {
        await using var command = new NpgsqlCommand("""
            SELECT account_id FROM billing.subscriptions WHERE provider = 'stripe' AND provider_subscription_id = $1
            """, transaction.Connection, transaction);
        command.Parameters.AddWithValue(reference);
        return await command.ExecuteScalarAsync(cancellation) as Guid?;
    }

    internal async Task SaveAsync(NpgsqlTransaction transaction, Guid accountId, Subscription value,
        CancellationToken cancellation)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO billing.subscriptions (account_id, provider, provider_subscription_id, status,
                paid_through_at, checkout_attempt, checkout_session_id, provider_customer_id)
            VALUES ($1, $2, $3, $4, $5, $6, $7, $8)
            ON CONFLICT (account_id) DO UPDATE SET provider = excluded.provider,
                provider_subscription_id = excluded.provider_subscription_id, status = excluded.status,
                paid_through_at = excluded.paid_through_at, checkout_attempt = excluded.checkout_attempt,
                checkout_session_id = excluded.checkout_session_id, provider_customer_id = excluded.provider_customer_id,
                updated_at = CURRENT_TIMESTAMP
            """, transaction.Connection, transaction);
        command.Parameters.AddWithValue(accountId);
        command.Parameters.AddWithValue(value.Provider);
        command.Parameters.AddWithValue(NpgsqlDbType.Text, (object?)value.Reference ?? DBNull.Value);
        command.Parameters.AddWithValue(value.Status);
        command.Parameters.AddWithValue(NpgsqlDbType.TimestampTz, (object?)value.PaidThroughAt ?? DBNull.Value);
        command.Parameters.AddWithValue(NpgsqlDbType.Uuid, (object?)value.CheckoutAttempt ?? DBNull.Value);
        command.Parameters.AddWithValue(NpgsqlDbType.Text, (object?)value.CheckoutSessionId ?? DBNull.Value);
        command.Parameters.AddWithValue(NpgsqlDbType.Text, (object?)value.Customer ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(cancellation);
    }

    internal async Task EnqueueEventAsync(NpgsqlDataSource database, BillingEvent value, CancellationToken cancellation)
    {
        await using var command = database.CreateCommand("""
            INSERT INTO billing.payment_events (id, provider, provider_event_id, event_type, provider_object_id, next_attempt_at)
            VALUES ($1, 'stripe', $2, $3, $4, now())
            ON CONFLICT (provider, provider_event_id) DO NOTHING
            """);
        command.Parameters.AddWithValue(Guid.NewGuid());
        command.Parameters.AddWithValue(value.Id);
        command.Parameters.AddWithValue(value.Type);
        command.Parameters.AddWithValue(value.Reference);
        await command.ExecuteNonQueryAsync(cancellation);
    }

    internal async Task<BillingEvent?> TakeEventAsync(NpgsqlTransaction transaction, CancellationToken cancellation)
    {
        await using var command = new NpgsqlCommand("""
            SELECT provider_event_id, event_type, provider_object_id FROM billing.payment_events
            WHERE provider = 'stripe' AND next_attempt_at <= now()
            ORDER BY next_attempt_at, id LIMIT 1 FOR UPDATE SKIP LOCKED
            """, transaction.Connection, transaction);
        await using var reader = await command.ExecuteReaderAsync(cancellation);
        return await reader.ReadAsync(cancellation)
            ? new(reader.GetString(0), reader.GetString(1), reader.GetString(2))
            : null;
    }

    internal async Task CompleteEventAsync(NpgsqlTransaction transaction, string id, string outcome,
        CancellationToken cancellation)
    {
        await using var command = new NpgsqlCommand("""
            UPDATE billing.payment_events SET outcome = $2, processed_at = statement_timestamp(),
                next_attempt_at = CASE WHEN $2 = 'error' THEN statement_timestamp() + interval '10 seconds' ELSE NULL END
            WHERE provider = 'stripe' AND provider_event_id = $1
            """, transaction.Connection, transaction);
        command.Parameters.AddWithValue(id);
        command.Parameters.AddWithValue(outcome);
        await command.ExecuteNonQueryAsync(cancellation);
    }

    internal async Task AuditEventAsync(NpgsqlTransaction transaction, Guid accountId, string eventId, string status,
        CancellationToken cancellation)
    {
        await using var command = new NpgsqlCommand("SELECT identity.api_record_stripe_event($1, $2, $3)",
            transaction.Connection, transaction);
        command.Parameters.AddWithValue(accountId);
        command.Parameters.AddWithValue(eventId);
        command.Parameters.AddWithValue(status);
        await command.ExecuteNonQueryAsync(cancellation);
    }

    public async Task DeleteAsync(NpgsqlTransaction transaction, Guid accountId, CancellationToken cancellation)
    {
        await using var command = new NpgsqlCommand("DELETE FROM billing.subscriptions WHERE account_id = $1",
            transaction.Connection, transaction);
        command.Parameters.AddWithValue(accountId);
        await command.ExecuteNonQueryAsync(cancellation);
    }
}
