using System.Globalization;
using System.Text.Json.Nodes;
using CspCommerce.Api.Domain;

namespace CspCommerce.Api.PartnerCenter;

public sealed record RefundableDetail(int Quantity, DateTimeOffset AllowedUntil);

/// <summary>What a customer can still remove from a subscription right now, read from the live resource.</summary>
public sealed record RefundableDto(int CurrentQuantity, int ReducibleQuantity, IReadOnlyList<RefundableDetail> Windows);

/// <summary>The fields of a live Partner Center subscription that NCE rules depend on, read fresh before any change.</summary>
public sealed record NceSubscriptionState(
    string Id,
    string? Status,
    int Quantity,
    bool IsTrial,
    DateTimeOffset? CancellationAllowedUntil,
    IReadOnlyList<RefundableDetail> Refundable)
{
    public static NceSubscriptionState FromResource(JsonObject s)
    {
        var details = s["refundableQuantity"]?["details"]?.AsArray()
            .Select(d => new RefundableDetail(d!["quantity"]!.GetValue<int>(), Date(d["allowedUntilDateTime"])!.Value))
            .ToList() ?? [];
        return new NceSubscriptionState(
            s["id"]!.GetValue<string>(),
            s["status"]?.GetValue<string>(),
            s["quantity"]?.GetValue<int>() ?? 0,
            s["isTrial"]?.GetValue<bool>() ?? false,
            Date(s["cancellationAllowedUntilDate"]),
            details);
    }

    private static DateTimeOffset? Date(JsonNode? node) =>
        node is null ? null : DateTimeOffset.Parse(node.GetValue<string>(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
}

public sealed record NceDecision(bool Allowed, string? Reason)
{
    public static readonly NceDecision Ok = new(true, null);
    public static NceDecision Deny(string reason) => new(false, reason);
}

/// <summary>
/// New-commerce rules checked immediately before a write, using the live subscription returned by Partner Center
/// (refundableQuantity, cancellationAllowedUntilDate) instead of hard-coded windows. Partner Center still has the
/// final word; these checks avoid sending requests that are known to fail.
/// </summary>
public static class NceRules
{
    /// <summary>Stable code (ProblemDetails <c>code</c>) when a cancellation is requested after the NCE window (SUBS-NEW-01).</summary>
    public const string CancellationWindowClosedCode = "subscription-cancel-window-closed";

    /// <summary>The subscription was just bought and Partner Center has not returned its ID yet: it cannot be changed.</summary>
    public const string SubscriptionNotYetSyncedCode = "subscription-not-yet-synced";

    /// <summary>The order has term licenses and the purchase conditions were not accepted (CART-TERMS-01).</summary>
    public const string PurchaseTermsRequiredCode = "order-purchase-terms-required";

    private static readonly Dictionary<string, string[]> AllowedBillingByTerm = new(StringComparer.OrdinalIgnoreCase)
    {
        ["P1M"] = ["monthly"],
        ["P1Y"] = ["monthly", "annual"],
        ["P3Y"] = ["monthly", "annual", "triennial"],
    };

    public static NceDecision ValidatePurchase(CatalogItem item, int quantity)
    {
        if (string.IsNullOrWhiteSpace(item.PartnerCenterProductId) || string.IsNullOrWhiteSpace(item.PartnerCenterSkuId) ||
            string.IsNullOrWhiteSpace(item.PartnerCenterAvailabilityId))
        {
            return NceDecision.Deny("The catalog item is not fully mapped (product, SKU and availability are required).");
        }
        if (item.TermDuration is null || !AllowedBillingByTerm.TryGetValue(item.TermDuration, out var cycles))
        {
            return NceDecision.Deny($"Unsupported term duration '{item.TermDuration}'.");
        }
        if (item.BillingCycle is null || !cycles.Contains(item.BillingCycle, StringComparer.OrdinalIgnoreCase))
        {
            return NceDecision.Deny($"Billing cycle '{item.BillingCycle}' is not valid for term {item.TermDuration}.");
        }
        if (quantity < item.MinQuantity || quantity > item.MaxQuantity)
        {
            return NceDecision.Deny($"Quantity must be between {item.MinQuantity} and {item.MaxQuantity}.");
        }
        return NceDecision.Ok;
    }

    /// <summary>Licenses that can still be removed: refundable quantities whose window has not expired.</summary>
    public static int ReducibleQuantity(NceSubscriptionState s, DateTimeOffset now) =>
        s.Refundable.Where(d => d.AllowedUntil > now).Sum(d => d.Quantity);

    public static NceDecision ValidateQuantityChange(NceSubscriptionState s, int newQuantity, DateTimeOffset now)
    {
        if (!string.Equals(s.Status, "active", StringComparison.OrdinalIgnoreCase))
        {
            return NceDecision.Deny($"Subscription is {s.Status}; only active subscriptions can change quantity.");
        }
        if (s.IsTrial)
        {
            return NceDecision.Deny("Trial subscriptions cannot change quantity.");
        }
        if (newQuantity < 1)
        {
            return NceDecision.Deny("Quantity must be at least 1; use a cancellation to remove the subscription.");
        }
        if (newQuantity == s.Quantity)
        {
            return NceDecision.Deny("The requested quantity equals the current quantity.");
        }
        if (newQuantity < s.Quantity)
        {
            var reduction = s.Quantity - newQuantity;
            var reducible = ReducibleQuantity(s, now);
            if (reduction > reducible)
            {
                return NceDecision.Deny($"Only {reducible} license(s) can be removed now; NCE allows reductions only within 7 days of purchase, renewal or mid-term additions.");
            }
        }
        return NceDecision.Ok;
    }

    /// <summary>
    /// Cancellation is allowed until the resource's <c>cancellationAllowedUntilDate</c>; <paramref name="fallbackUntil"/>
    /// (purchase + 168 h, SUBS-NEW-01) applies only when Partner Center does not return that field.
    /// </summary>
    public static NceDecision ValidateCancellation(NceSubscriptionState s, DateTimeOffset now, DateTimeOffset? fallbackUntil = null)
    {
        if (!string.Equals(s.Status, "active", StringComparison.OrdinalIgnoreCase))
        {
            return NceDecision.Deny($"Subscription is {s.Status}; only active subscriptions can be cancelled.");
        }
        if ((s.CancellationAllowedUntil ?? fallbackUntil) is not { } until || until <= now)
        {
            return NceDecision.Deny($"{CancellationWindowClosedCode}: the NCE cancellation window has closed for this subscription.");
        }
        return NceDecision.Ok;
    }
}
