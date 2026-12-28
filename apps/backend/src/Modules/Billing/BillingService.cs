using Npgsql;

namespace Netflix.Modules.Billing;

public enum BillingOutcome { Ok, Forbidden, Conflict, Unavailable }
public sealed record SubscriptionSummary(string Status, DateTime? PaidThroughAt, bool Premium, bool CheckoutAvailable);

public sealed class BillingService(NpgsqlDataSource database, SubscriptionStore store, IBillingProvider provider,
    BillingSettings settings)
{
    private bool CheckoutEnabled => provider.Available && settings.CheckoutEnabled;

    public async Task<SubscriptionSummary> GetSubscriptionAsync(Guid accountId, CancellationToken cancellation)
    {
        var value = await store.FindAsync(database, accountId, cancellation);
        var now = DateTime.UtcNow;
        var status = value is { Status: "cancel_at_period_end", PaidThroughAt: { } cutoff } && cutoff <= now
            ? "expired" : value?.Status ?? "free";
        return new(status, value?.PaidThroughAt, value?.IsPremium(now) ?? false, CheckoutEnabled && CanCheckout(value, now));
    }

    private static bool CanCheckout(Subscription? value, DateTime now) => value is null or
    { Provider: "stripe", Status: "pending", Reference: null } or { Provider: "stripe", Status: "expired" } ||
        value is { Provider: "stripe", Status: "cancel_at_period_end", Reference: not null, PaidThroughAt: { } cutoff } &&
        cutoff <= now;

    public async Task<(BillingOutcome Outcome, string? Url)> CheckoutAsync(Guid accountId, CancellationToken cancellation)
    {
        if (!CheckoutEnabled)
            return (BillingOutcome.Unavailable, null);
        await using var connection = await database.OpenConnectionAsync(cancellation);
        await using var transaction = await connection.BeginTransactionAsync(cancellation);
        if (!await store.LockAccountAsync(transaction, accountId, requireVerifiedEmail: true, cancellation))
            return (BillingOutcome.Forbidden, null);
        var existing = await store.LockAsync(transaction, accountId, cancellation);
        if (!CanCheckout(existing, DateTime.UtcNow))
            return (BillingOutcome.Conflict, null);

        try
        {
            if (existing is { Status: "cancel_at_period_end", Reference: { } priorId } &&
                (await provider.ReadSubscriptionAsync(priorId, cancellation)).Status is not ("canceled" or "incomplete_expired"))
                return (BillingOutcome.Conflict, null);
            if (existing is { Status: "pending", CheckoutSessionId: { } id })
            {
                var session = await provider.ReadCheckoutAsync(id, cancellation);
                if (session.Status == "open")
                    return session.Url is { } url ? (BillingOutcome.Ok, url) : (BillingOutcome.Unavailable, null);
                if (session.Status != "expired")
                    return (BillingOutcome.Conflict, null);
            }

            var attempt = Guid.NewGuid();
            var created = await provider.CreateCheckoutAsync(accountId, attempt, settings, cancellation);
            await store.SaveAsync(transaction, accountId,
                new("stripe", null, "pending", CheckoutAttempt: attempt, CheckoutSessionId: created.Id), cancellation);
            await transaction.CommitAsync(cancellation);
            return (BillingOutcome.Ok, created.Url);
        }
        catch (BillingProviderException)
        {
            return (BillingOutcome.Unavailable, null);
        }
    }

    public async Task<BillingOutcome> CancelAsync(Guid accountId, CancellationToken cancellation)
    {
        await using var connection = await database.OpenConnectionAsync(cancellation);
        await using var transaction = await connection.BeginTransactionAsync(cancellation);
        if (!await store.LockAccountAsync(transaction, accountId, requireVerifiedEmail: false, cancellation))
            return BillingOutcome.Forbidden;
        var existing = await store.LockAsync(transaction, accountId, cancellation);
        if (existing is { Provider: "stripe", Status: "cancel_at_period_end" })
            return BillingOutcome.Ok;
        if (existing is not { Provider: "stripe", Reference: { } id, Status: "active" or "past_due" })
            return BillingOutcome.Conflict;

        try
        {
            var current = await provider.CancelAtPeriodEndAsync(id, cancellation);
            if (existing.Apply(current, verifiedPaidThrough: null) is not { } updated)
                return BillingOutcome.Conflict;

            await store.SaveAsync(transaction, accountId, updated, cancellation);
            await transaction.CommitAsync(cancellation);
            return BillingOutcome.Ok;
        }
        catch (BillingProviderException)
        {
            return BillingOutcome.Unavailable;
        }
    }

    public async Task<bool> ReceiveAsync(BillingEvent value, CancellationToken cancellation)
    {
        if (!CheckoutEnabled)
            return false;

        await store.EnqueueEventAsync(database, value, cancellation);
        return true;
    }

    public async Task<bool> ProcessNextEventAsync(CancellationToken cancellation)
    {
        if (!CheckoutEnabled)
            return false;

        await using var connection = await database.OpenConnectionAsync(cancellation);
        await using var transaction = await connection.BeginTransactionAsync(cancellation);
        // The row lock claims the event until commit, so an interrupted worker leaves it available for retry.
        if (await store.TakeEventAsync(transaction, cancellation) is not { } value)
            return false;

        await transaction.SaveAsync("payment_event", cancellation);
        string outcome;
        try
        {
            outcome = await ReconcileAsync(transaction, value, cancellation) ? "processed" : "ignored";
        }
        catch (Exception error) when (error is BillingProviderException or PostgresException)
        {
            await transaction.RollbackAsync("payment_event", cancellation);
            outcome = "error";
        }
        await store.CompleteEventAsync(transaction, value.Id, outcome, cancellation);
        await transaction.CommitAsync(cancellation);
        return true;
    }

    private async Task<bool> ReconcileAsync(NpgsqlTransaction transaction, BillingEvent value, CancellationToken cancellation)
    {
        string? reference;
        DateTime? paidThrough = null;
        if (value.Type is "invoice.paid" or "invoice.payment_failed" && StripeBillingProvider.ValidId(value.Reference, "in_"))
        {
            var invoice = await provider.ReadInvoiceAsync(value.Reference, settings.PremiumPriceId, cancellation);
            reference = invoice.SubscriptionId;
            if (value.Type == "invoice.paid")
                paidThrough = invoice.PaidThroughAt;
        }
        else if (value.Type is "customer.subscription.updated" or "customer.subscription.deleted" &&
            StripeBillingProvider.ValidId(value.Reference, "sub_"))
            reference = value.Reference;
        else
            return false;

        if (reference is null)
            return false;
        var mapped = await store.FindAccountAsync(transaction, reference, cancellation);
        var account = mapped ?? (await provider.ReadSubscriptionAsync(reference, cancellation)).AccountId;
        if (account is not { } accountId ||
            !await store.LockAccountAsync(transaction, accountId, requireVerifiedEmail: false, cancellation) ||
            await store.LockAsync(transaction, accountId, cancellation) is not { Provider: "stripe" } existing ||
            existing.Status == "expired" || (existing.Reference is not null && existing.Reference != reference))
            return false;

        // Read the current provider state under the account lock so event order never defines local state.
        var current = await provider.ReadSubscriptionAsync(reference, cancellation);
        if (existing.CheckoutAttempt is { } attempt && (current.AccountId != accountId || current.CheckoutAttempt != attempt))
            return false;
        if (existing.CheckoutAttempt is null && existing.Reference != reference)
            return false;
        if (existing.Apply(current, paidThrough) is not { } updated || updated == existing)
            return false;

        await store.SaveAsync(transaction, accountId, updated, cancellation);
        await store.AuditEventAsync(transaction, accountId, value.Id, updated.Status, cancellation);
        return true;
    }
}
