using System.Net.Http.Json;
using System.Text.Json;

namespace Netflix.Modules.Billing;

public sealed record BillingSettings(string? PremiumPriceId, string? WebhookSecret, string? PublicOrigin)
{
    public Uri? ReturnOrigin { get; } = ValidateOrigin(PublicOrigin?.Trim());
    public bool CheckoutEnabled => StripeBillingProvider.ValidId(PremiumPriceId, "price_") &&
        WebhookSecret is { Length: > 6 } && WebhookSecret.StartsWith("whsec_", StringComparison.Ordinal) && ReturnOrigin is not null;

    private static Uri? ValidateOrigin(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)) &&
        uri.UserInfo.Length == 0 && uri.PathAndQuery == "/" && uri.Fragment.Length == 0 ? uri : null;
}

public sealed record ProviderSubscription(string Id, string Status, bool CancelAtPeriodEnd, string Customer,
    Guid? AccountId, Guid? CheckoutAttempt);
public sealed record ProviderCheckout(string Id, string Status, string? Url, string? SubscriptionId);
public sealed record ProviderInvoice(string? SubscriptionId, DateTime? PaidThroughAt);

public interface IBillingProvider
{
    bool Available { get; }
    Task<ProviderCheckout> CreateCheckoutAsync(Guid accountId, Guid attempt, BillingSettings settings,
        CancellationToken cancellation);
    Task<ProviderCheckout> ReadCheckoutAsync(string id, CancellationToken cancellation);
    Task<ProviderSubscription> ReadSubscriptionAsync(string id, CancellationToken cancellation);
    Task<ProviderSubscription> CancelAtPeriodEndAsync(string id, CancellationToken cancellation);
    Task<ProviderInvoice> ReadInvoiceAsync(string id, string? priceId, CancellationToken cancellation);
}

internal sealed class BillingProviderException : Exception { }

public sealed class StripeBillingProvider(HttpClient client) : IBillingProvider
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    public bool Available => client.DefaultRequestHeaders.Authorization is { Scheme: "Bearer", Parameter: { } key } &&
        (key.StartsWith("sk_test_", StringComparison.Ordinal) || key.StartsWith("rk_test_", StringComparison.Ordinal));

    public async Task<ProviderCheckout> CreateCheckoutAsync(Guid accountId, Guid attempt, BillingSettings settings,
        CancellationToken cancellation)
    {
        using var body = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["mode"] = "subscription",
            ["line_items[0][price]"] = settings.PremiumPriceId!,
            ["line_items[0][quantity]"] = "1",
            ["payment_method_types[0]"] = "card",
            ["client_reference_id"] = accountId.ToString(),
            ["subscription_data[metadata][account_id]"] = accountId.ToString(),
            ["subscription_data[metadata][checkout_attempt]"] = attempt.ToString(),
            ["success_url"] = new Uri(settings.ReturnOrigin!, "/account/subscription?checkout=success").AbsoluteUri,
            ["cancel_url"] = new Uri(settings.ReturnOrigin!, "/account/subscription?checkout=cancelled").AbsoluteUri,
        });
        var checkout = await SendAsync<StripeCheckout>(HttpMethod.Post, "checkout/sessions", cancellation, body,
            attempt.ToString());
        var result = ParseCheckout(checkout);
        return result is { Status: "open", Url: not null } ? result : throw new BillingProviderException();
    }

    public async Task<ProviderCheckout> ReadCheckoutAsync(string id, CancellationToken cancellation)
    {
        var checkout = await SendAsync<StripeCheckout>(HttpMethod.Get, Resource("checkout/sessions", id, "cs_test_"),
            cancellation);
        return ParseCheckout(checkout, id);
    }

    internal async Task<ProviderCheckout> ExpireCheckoutAsync(string id, CancellationToken cancellation)
    {
        var checkout = await SendAsync<StripeCheckout>(HttpMethod.Post,
            Resource("checkout/sessions", id, "cs_test_") + "/expire", cancellation);
        return ParseCheckout(checkout, id);
    }

    private static ProviderCheckout ParseCheckout(StripeCheckout checkout, string? expected = null)
    {
        if (!ValidId(checkout.Id, "cs_test_") || (expected is not null && checkout.Id != expected) ||
            checkout.Status is not ("open" or "complete" or "expired") ||
            (checkout.Subscription is not null && !ValidId(checkout.Subscription, "sub_")))
            throw new BillingProviderException();

        var hosted = Uri.TryCreate(checkout.Url, UriKind.Absolute, out var url) &&
            url.Scheme == Uri.UriSchemeHttps && url.Host == "checkout.stripe.com" && url.UserInfo.Length == 0 &&
            url.IsDefaultPort ? url.AbsoluteUri : null;
        return new(checkout.Id!, checkout.Status, hosted, checkout.Subscription);
    }

    public async Task<ProviderSubscription> ReadSubscriptionAsync(string id, CancellationToken cancellation) =>
        ParseSubscription(await SendAsync<StripeSubscription>(HttpMethod.Get, Resource("subscriptions", id, "sub_"),
            cancellation), id);

    public async Task<ProviderSubscription> CancelAtPeriodEndAsync(string id, CancellationToken cancellation)
    {
        var path = Resource("subscriptions", id, "sub_");
        using var body = new FormUrlEncodedContent([new("cancel_at_period_end", "true")]);
        var result = ParseSubscription(await SendAsync<StripeSubscription>(HttpMethod.Post, path, cancellation, body), id);
        return result is { CancelAtPeriodEnd: true } or { Status: "canceled" }
            ? result : throw new BillingProviderException();
    }

    private static ProviderSubscription ParseSubscription(StripeSubscription value, string id)
    {
        if (value.Id != id || !ValidId(value.Customer, "cus_") || value.CancelAtPeriodEnd is null ||
            value.Status is not ("active" or "past_due" or "canceled" or "incomplete" or "incomplete_expired" or
                "unpaid" or "paused" or "trialing"))
            throw new BillingProviderException();

        return new(id, value.Status, value.CancelAtPeriodEnd.Value, value.Customer!,
            Metadata("account_id"), Metadata("checkout_attempt"));

        Guid? Metadata(string key) => value.Metadata is not null && value.Metadata.TryGetValue(key, out var field) &&
            Guid.TryParse(field, out var parsed) ? parsed : null;
    }

    public async Task<ProviderInvoice> ReadInvoiceAsync(string id, string? priceId, CancellationToken cancellation)
    {
        var invoice = await SendAsync<StripeInvoice>(HttpMethod.Get, Resource("invoices", id, "in_"), cancellation);
        if (invoice.Id != id || (invoice.Subscription is not null && !ValidId(invoice.Subscription, "sub_")))
            throw new BillingProviderException();

        // Invoice-level period_end describes invoicing, not the service period of the recurring price.
        var seconds = invoice.Status == "paid" && priceId is not null ? invoice.Lines?.Data?
            .Where(line => line.Type == "subscription" && line.Proration == false && line.Price?.Id == priceId)
            .Max(line => line.Period?.End) : null;
        if (seconds is not null && seconds is (< 1 or > 253402300799))
            throw new BillingProviderException();
        return new(invoice.Subscription, seconds is null ? null : DateTimeOffset.FromUnixTimeSeconds(seconds.Value).UtcDateTime);
    }

    internal static bool ValidId(string? id, string prefix) => id is { Length: <= 120 } &&
        id.Length > prefix.Length && id.StartsWith(prefix, StringComparison.Ordinal) &&
        id[prefix.Length..].All(char.IsAsciiLetterOrDigit);

    private static string Resource(string collection, string id, string prefix) => ValidId(id, prefix)
        ? $"{collection}/{id}" : throw new BillingProviderException();

    private async Task<T> SendAsync<T>(HttpMethod method, string path, CancellationToken cancellation,
        HttpContent? content = null, string? idempotencyKey = null) where T : StripeObject
    {
        if (!Available)
            throw new BillingProviderException();
        using var request = new HttpRequestMessage(method, path) { Content = content };
        request.Headers.Add("Stripe-Version", "2024-06-20");
        if (idempotencyKey is not null)
            request.Headers.Add("Idempotency-Key", idempotencyKey);

        try
        {
            using var response = await client.SendAsync(request, cancellation);
            if (response.IsSuccessStatusCode &&
                await response.Content.ReadFromJsonAsync<T>(Json, cancellation) is { Livemode: false } value)
                return value;
        }
        catch (Exception error) when (!cancellation.IsCancellationRequested &&
            error is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException)
        {
            throw new BillingProviderException();
        }
        throw new BillingProviderException();
    }

    private abstract record StripeObject(bool? Livemode);
    private sealed record StripeCheckout(bool? Livemode, string? Id, string? Status, string? Url, string? Subscription)
        : StripeObject(Livemode);
    private sealed record StripeSubscription(bool? Livemode, string? Id, string? Status, bool? CancelAtPeriodEnd,
        string? Customer, Dictionary<string, string>? Metadata) : StripeObject(Livemode);
    private sealed record StripeInvoice(bool? Livemode, string? Id, string? Subscription, string? Status, InvoiceLines? Lines)
        : StripeObject(Livemode);
    private sealed record InvoiceLines(InvoiceLine[]? Data);
    private sealed record InvoiceLine(string? Type, bool? Proration, InvoicePrice? Price, InvoicePeriod? Period);
    private sealed record InvoicePrice(string? Id);
    private sealed record InvoicePeriod(long? End);
}
