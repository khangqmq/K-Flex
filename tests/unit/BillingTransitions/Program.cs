using Netflix.Modules.Billing;

var now = new DateTime(2026, 12, 27, 0, 0, 0, DateTimeKind.Utc);
var paidThrough = now.AddDays(1);
var current = new ProviderSubscription("sub_current", "active", false, "cus_fixture", null, null);
var pending = new Subscription("stripe", null, "pending");
Check(pending.Apply(current, null) is { Status: "pending" }, "Provider state alone cannot activate Premium.");

var active = pending.Apply(current, paidThrough)!;
Check(active.Status == "active" && active.IsPremium(now), "Verified paid time activates Premium.");
Check(active.Apply(current with { Status = "incomplete" }, null) is null, "Active cannot regress to incomplete.");
Check(active.Apply(current with { Id = "sub_previous" }, paidThrough) is null, "Old subscriptions cannot change access.");

var pastDue = active.Apply(current with { Status = "past_due" }, null)!;
Check(pastDue.Status == "past_due" && pastDue.IsPremium(now) && !pastDue.IsPremium(paidThrough),
    "A failed renewal retains only the paid period.");

var scheduled = active.Apply(current with { CancelAtPeriodEnd = true }, now)!;
Check(scheduled.Status == "cancel_at_period_end" && scheduled.PaidThroughAt == paidThrough &&
    scheduled.IsPremium(now) && !scheduled.IsPremium(paidThrough), "Scheduled cancellation preserves the full paid period.");

var expired = scheduled.Apply(current with { Status = "canceled" }, null)!;
Check(expired.Status == "expired" && expired.Apply(current, paidThrough.AddDays(30)) is null,
    "A terminal subscription cannot reactivate when payment arrives out of order.");
Console.WriteLine("A12 billing transition checks passed");

static void Check(bool condition, string description)
{
    if (!condition)
        throw new InvalidOperationException(description);
}
