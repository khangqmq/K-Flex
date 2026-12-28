using System.Net.Http.Json;
using System.Text.Json;

namespace Netflix.Modules.Billing;

public interface ISubscriptionCancellation
{
    Task<bool> CancelAsync(Subscription subscription, CancellationToken cancellation);
}

public sealed class StripeCancellation(HttpClient client) : ISubscriptionCancellation
{
    public async Task<bool> CancelAsync(Subscription subscription, CancellationToken cancellation)
    {
        var reference = subscription.Reference;
        if (subscription.Provider != "stripe" || client.DefaultRequestHeaders.Authorization is null)
            return false;

        try
        {
            if (reference is null && subscription.CheckoutSessionId is { } sessionId)
            {
                var provider = new StripeBillingProvider(client);
                var session = await provider.ReadCheckoutAsync(sessionId, cancellation);
                if (session.Status == "open")
                    session = await provider.ExpireCheckoutAsync(sessionId, cancellation);
                if (session.Status == "expired")
                    return true;
                reference = session.SubscriptionId;
            }
            if (reference is null || !StripeBillingProvider.ValidId(reference, "sub_"))
                return false;

            var path = $"subscriptions/{reference}";
            using var existing = await client.GetAsync(path, cancellation);
            var status = await ReadStatus(existing, reference, cancellation);
            if (status is null)
                return false;
            // A retry after a successful cancellation can finish the local delete.
            if (status == "canceled")
                return true;

            using var result = await client.DeleteAsync(path, cancellation);
            return await ReadStatus(result, reference, cancellation) == "canceled";
        }
        catch (Exception error) when (!cancellation.IsCancellationRequested &&
            error is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException or
                BillingProviderException)
        {
            return false;
        }
    }

    private static async Task<string?> ReadStatus(HttpResponseMessage response, string reference,
        CancellationToken cancellation)
    {
        if (!response.IsSuccessStatusCode)
            return null;
        var value = await response.Content.ReadFromJsonAsync<StripeSubscription>(cancellation);
        return value is { Livemode: false } && value.Id == reference ? value.Status : null;
    }

    private sealed record StripeSubscription(string? Id, string? Status, bool? Livemode);
}
