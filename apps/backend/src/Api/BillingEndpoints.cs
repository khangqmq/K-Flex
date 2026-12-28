using System.Security.Claims;
using Netflix.Modules.Billing;
using Npgsql;

namespace Netflix.Api;

internal static class BillingEndpoints
{
    private const int MaxWebhookBytes = 128 * 1024;

    internal static void MapBilling(this WebApplication app)
    {
        var group = app.MapGroup("/api/billing");
        group.MapGet("/subscription", Subscription).RequireAuthorization();
        group.MapPost("/checkout", Checkout).RequireAuthorization(AuthEndpoints.VerifiedEmailPolicy);
        group.MapPost("/cancel", Cancel).RequireAuthorization();
        group.MapPost("/webhook", Webhook).AllowAnonymous();
    }

    private static Guid AccountId(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private static async Task<IResult> Subscription(ClaimsPrincipal user, BillingService billing, CancellationToken cancellation) =>
        Results.Ok(await billing.GetSubscriptionAsync(AccountId(user), cancellation));

    private static async Task<IResult> Checkout(ClaimsPrincipal user, BillingService billing, CancellationToken cancellation)
    {
        var (outcome, url) = await billing.CheckoutAsync(AccountId(user), cancellation);
        return outcome == BillingOutcome.Ok ? Results.Ok(new { url }) : Failure(outcome);
    }

    private static async Task<IResult> Cancel(ClaimsPrincipal user, BillingService billing, CancellationToken cancellation)
    {
        var outcome = await billing.CancelAsync(AccountId(user), cancellation);
        return outcome == BillingOutcome.Ok ? Results.NoContent() : Failure(outcome);
    }

    private static IResult Failure(BillingOutcome outcome) => outcome switch
    {
        BillingOutcome.Forbidden => Results.Problem(statusCode: 403, title: "Billing access is unavailable for this account."),
        BillingOutcome.Conflict => Results.Problem(statusCode: 409, title: "The current subscription does not allow this operation."),
        _ => Results.Problem(statusCode: 503, title: "Sandbox billing is unavailable. Try again later."),
    };

    private static async Task<IResult> Webhook(HttpRequest request, BillingSettings settings, BillingService billing,
        CancellationToken cancellation)
    {
        if (settings.WebhookSecret is not { Length: > 6 } secret || !secret.StartsWith("whsec_", StringComparison.Ordinal))
            return Failure(BillingOutcome.Unavailable);
        if (!request.Headers.TryGetValue("Stripe-Signature", out var signature))
            return Results.Problem(statusCode: 400, title: "Invalid Stripe webhook.");
        if (request.ContentLength > MaxWebhookBytes)
            return Results.Problem(statusCode: 413, title: "Stripe webhook is too large.");

        var bytes = new byte[MaxWebhookBytes + 1];
        var size = await request.Body.ReadAtLeastAsync(bytes, bytes.Length, false, cancellation);
        if (size > MaxWebhookBytes)
            return Results.Problem(statusCode: 413, title: "Stripe webhook is too large.");

        var value = BillingEvent.Verify(bytes.AsMemory(0, size), signature.ToString(), secret, DateTimeOffset.UtcNow);
        if (value is null)
            return Results.Problem(statusCode: 400, title: "Invalid Stripe webhook.");
        try
        {
            return await billing.ReceiveAsync(value, cancellation) ? Results.NoContent() : Failure(BillingOutcome.Unavailable);
        }
        catch (NpgsqlException)
        {
            return Failure(BillingOutcome.Unavailable);
        }
    }
}
