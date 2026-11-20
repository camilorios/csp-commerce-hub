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

    // SUBS-QTY-01: license changes requested from "Mis suscripciones".

    /// <summary>A reduction outside the portal's window (6 days) and beyond the licenses still refundable.</summary>
    public const string QuantityWindowClosedCode = "subscription-quantity-window-closed";

    /// <summary>The new quantity would be below 1 (use Cancelar to remove the subscription) or the plan's minimum.</summary>
    public const string QuantityBelowMinimumCode = "subscription-quantity-below-minimum";

    /// <summary>The new quantity exceeds the plan's maximum.</summary>
    public const string QuantityAboveMaximumCode = "subscription-quantity-above-maximum";

    /// <summary>The new quantity equals the current one.</summary>
    public const string QuantityUnchangedCode = "subscription-quantity-unchanged";

    /// <summary>Another change of this subscription is still pending approval or being applied.</summary>
    public const string QuantityChangePendingCode = "subscription-quantity-change-pending";

    /// <summary>The subscription has no license quantity the portal can change (Azure plan, non-NCE, the partner's own service).</summary>
    public const string QuantityNotSupportedCode = "subscription-quantity-not-supported";

    /// <summary>The subscription is not active (suspended, deleted, missing in Microsoft) or is a trial.</summary>
    public const string QuantityNotActiveCode = "subscription-quantity-not-active";

    /// <summary>Partner Center could not be read to confirm which licenses can still be removed; nothing was changed.</summary>
    public const string QuantityVerificationFailedCode = "subscription-quantity-verification-failed";

    /// <summary>Status of an applied change: Partner Center rejected it (see the provisioning detail).</summary>
    public const string QuantityApplyFailedCode = "subscription-quantity-apply-failed";

    /// <summary>Status of an applied change: its outcome is unknown and a platform admin must reconcile it.</summary>
    public const string QuantityNeedsReconciliationCode = "subscription-quantity-needs-reconciliation";

    /// <summary>Status of a change: the partner rejected the request.</summary>
    public const string QuantityRejectedCode = "subscription-quantity-rejected";

    /// <summary>CATALOG-SYNC-01: whether the portal can sell this NCE term and billing cycle.</summary>
    public static bool IsSupportedTerm(string? term, string? billingCycle) =>
        term is not null && billingCycle is not null && AllowedBillingByTerm.TryGetValue(term, out var cycles) &&
        cycles.Contains(billingCycle, StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, string[]> AllowedBillingByTerm = new(StringComparer.OrdinalIgnoreCase)
    {
        ["P1M"] = ["monthly"],
        ["P1Y"] = ["monthly", "annual"],
        ["P3Y"] = ["monthly", "annual", "triennial"],
    };

    public static NceDecision ValidatePurchase(CatalogItem item, int quantity)
    {
        if (item.UnavailableSince is not null)
        {
            // CATALOG-SYNC-01: the catalog sync found that Partner Center no longer offers it.
            return NceDecision.Deny("Partner Center no longer offers this product, SKU, term and billing cycle (marked unavailable by the catalog sync).");
        }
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

    /// <summary>
    /// Licenses that can still be removed: refundable quantities whose window, closed <paramref name="margin"/> earlier
    /// than Microsoft's (SUBS-QTY-01, <see cref="CancellationWindow.Margin"/>), has not expired.
    /// </summary>
    public static int ReducibleQuantity(NceSubscriptionState s, DateTimeOffset now, TimeSpan margin = default) =>
        s.Refundable.Where(d => d.AllowedUntil - margin > now).Sum(d => d.Quantity);

    public static NceDecision ValidateQuantityChange(NceSubscriptionState s, int newQuantity, DateTimeOffset now, TimeSpan margin = default)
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
            var reducible = ReducibleQuantity(s, now, margin);
            if (reduction > reducible)
            {
                return NceDecision.Deny($"{QuantityWindowClosedCode}: Only {reducible} license(s) can be removed now; the portal allows reductions only within {CancellationWindow.MicrosoftHours - (int)margin.TotalHours} hours of a purchase, renewal or mid-term addition.");
            }
        }
        return NceDecision.Ok;
    }

    /// <summary>
    /// Cancellation is allowed until the resource's <c>cancellationAllowedUntilDate</c> minus <paramref name="margin"/>
    /// or <paramref name="portalUntil"/> (purchase + the portal window, SUBS-QTY-01), whichever comes first; either alone
    /// when the other is unknown (<see cref="CancellationWindow"/>).
    /// </summary>
    public static NceDecision ValidateCancellation(NceSubscriptionState s, DateTimeOffset now, DateTimeOffset? portalUntil = null, TimeSpan margin = default)
    {
        if (!string.Equals(s.Status, "active", StringComparison.OrdinalIgnoreCase))
        {
            return NceDecision.Deny($"Subscription is {s.Status}; only active subscriptions can be cancelled.");
        }
        var fromPartnerCenter = s.CancellationAllowedUntil?.Subtract(margin);
        var until = fromPartnerCenter is { } pc ? (portalUntil is { } p && p < pc ? p : pc) : portalUntil;
        if (until is null || until <= now)
        {
            return NceDecision.Deny($"{CancellationWindowClosedCode}: the NCE cancellation window has closed for this subscription.");
        }
        return NceDecision.Ok;
    }
}
