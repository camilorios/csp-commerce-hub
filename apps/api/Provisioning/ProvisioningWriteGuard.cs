using System.Text.Json.Nodes;
using CspCommerce.Api.Domain;

namespace CspCommerce.Api.Provisioning;

/// <summary>
/// QTY-REJECT-01: last, hard checks before a subscription write leaves for Partner Center. They do not replace the NCE rules
/// (<see cref="PartnerCenter.NceRules"/>); they make sure that, whatever happened upstream (an order rejected or withdrawn, an
/// operation whose kind does not match its line, a stale or hand-edited row), a license change can only change the quantity
/// to 1 or more and a subscription is only cancelled by an explicitly approved cancellation line.
/// </summary>
public static class ProvisioningWriteGuard
{
    /// <summary>Stable code written on an operation the guard refused (nothing was sent).</summary>
    public const string Code = "provisioning-write-guard";

    /// <summary>Statuses Partner Center uses to stop or remove a subscription: only a cancellation may ever send one.</summary>
    private static readonly string[] StoppingStatuses = ["deleted", "suspended", "disabled", "expired", "cancelled"];

    /// <summary>Whether the order may send writes at all: approved explicitly (by the partner or the customer's own confirmation) and not closed.</summary>
    public static string? CheckOrder(Order order, bool selfServiceMayCancel = false)
    {
        if (order.Lines.Any(l => !l.IsDeleted && l.Kind == OrderLineKind.Cancellation) && order.PartnerReviewedBy is null && !selfServiceMayCancel)
        {
            return $"{Code}: a cancellation needs the partner's explicit approval. Nothing was sent.";
        }
        if (order.Status is not (OrderStatus.Approved or OrderStatus.Provisioning or OrderStatus.ProvisioningFailed))
        {
            return $"{Code}: order is {order.Status}; only approved orders send writes to Partner Center. Nothing was sent.";
        }
        if (order.PartnerReviewedAt is null && !order.SelfServiceApproved)
        {
            return $"{Code}: order has no explicit approval. Nothing was sent.";
        }
        return null;
    }

    /// <summary>The operation must do what its line says, on the subscription its line targets.</summary>
    public static string? CheckOperation(ProvisioningOperation op, OrderLine line)
    {
        if (op.Kind != line.Kind || op.OrderLineId != line.Id || op.OrderId != line.OrderId)
        {
            return $"{Code}: operation {op.Kind} does not match its order line ({line.Kind}). Nothing was sent.";
        }
        if (line.IsDeleted)
        {
            return $"{Code}: the order line was removed. Nothing was sent.";
        }
        if (line.Kind != OrderLineKind.NewSubscription && line.TargetSubscriptionId is null)
        {
            return $"{Code}: the change has no target subscription. Nothing was sent.";
        }
        return null;
    }

    /// <summary>
    /// QTY-GUARD-01: the subscription about to be changed is the one the line targets, in the order's own organization, and
    /// Partner Center's live resource is that same subscription (same ID and same product as recorded locally). A row
    /// whose Partner Center ID is still a placeholder, or whose mapping drifted, is never written.
    /// </summary>
    public static string? CheckTarget(ProvisioningOperation op, OrderLine line, CustomerSubscription local, JsonObject resource)
    {
        if (local.Id != line.TargetSubscriptionId || local.OrganizationId != op.OrganizationId)
        {
            return $"{Code}: the target subscription does not belong to this order's organization. Nothing was sent.";
        }
        if (local.HasPlaceholderId || string.IsNullOrWhiteSpace(local.PartnerCenterSubscriptionId))
        {
            return $"{Code}: the subscription has no confirmed Partner Center ID yet. Nothing was sent.";
        }
        var liveId = resource["id"] is JsonValue i && i.TryGetValue<string>(out var id) ? id : null;
        if (!string.Equals(liveId, local.PartnerCenterSubscriptionId, StringComparison.OrdinalIgnoreCase))
        {
            return $"{Code}: Partner Center returned subscription {liveId ?? "(none)"} for {local.PartnerCenterSubscriptionId}. Nothing was sent.";
        }
        var liveOffer = resource["offerId"] is JsonValue o && o.TryGetValue<string>(out var offer) ? offer : null;
        if (!string.IsNullOrWhiteSpace(local.OfferId) && !string.IsNullOrWhiteSpace(liveOffer) &&
            !string.Equals(Product(local.OfferId), Product(liveOffer), StringComparison.OrdinalIgnoreCase))
        {
            return $"{Code}: the subscription's product in Partner Center ({liveOffer}) is not the one recorded ({local.OfferId}). Nothing was sent.";
        }
        return null;
    }

    private static string Product(string offerId) => offerId.Split(':')[0];

    /// <summary>
    /// The PATCH body about to be sent for <paramref name="line"/>, compared with the live resource it was built from:
    /// a quantity change keeps the live status (active) and sends a quantity of at least 1; a cancellation sends
    /// status "deleted" and nothing else of its own.
    /// </summary>
    public static string? CheckPatch(OrderLine line, string? liveStatus, int liveQuantity, JsonObject body)
    {
        var status = body["status"] is JsonValue s && s.TryGetValue<string>(out var text) ? text : null;
        var quantity = body["quantity"] is JsonValue q && q.TryGetValue<int>(out var n) ? n : (int?)null;
        switch (line.Kind)
        {
            case OrderLineKind.QuantityChange:
                if (line.Quantity < 1 || quantity is null || quantity < 1 || quantity != line.Quantity)
                {
                    return $"{Code}: a license change must send a quantity of at least 1 (requested {line.Quantity}). Nothing was sent.";
                }
                if (!string.Equals(status, liveStatus, StringComparison.OrdinalIgnoreCase) ||
                    StoppingStatuses.Contains(status ?? "", StringComparer.OrdinalIgnoreCase) ||
                    !string.Equals(status, "active", StringComparison.OrdinalIgnoreCase))
                {
                    return $"{Code}: a license change never changes the subscription's status (live {liveStatus}, body {status}). Nothing was sent.";
                }
                return null;
            case OrderLineKind.Cancellation:
                if (!string.Equals(status, "deleted", StringComparison.OrdinalIgnoreCase) || quantity != liveQuantity)
                {
                    return $"{Code}: a cancellation only sets status deleted. Nothing was sent.";
                }
                return null;
            default:
                return $"{Code}: {line.Kind} lines do not PATCH subscriptions. Nothing was sent.";
        }
    }

    /// <summary>Partner Center's limits for customer tags (https://learn.microsoft.com/en-us/partner-center/customers/manage-customers-with-tags).</summary>
    public const int MaxCustomerTags = 150;

    public const int MaxCustomerTagLength = 50;

    /// <summary>
    /// PLAN-TAGS-01: whether the Hub may write a customer's tags in Partner Center: the flag
    /// <c>PartnerCenter:Writes:CustomerTags</c> is on, writes are Live, the tenant is on the effective allowlist
    /// (<paramref name="tenantAllowed"/>, from <see cref="IPartnerCenterWriteAllowlist"/>, PROV-AUTO-03), the current tags were read,
    /// the result respects Partner Center's limits, and the only tags that change are plan tags («M365 = …»/«Azure = …») of
    /// <paramref name="line"/>: every other tag of the customer is kept exactly.
    /// </summary>
    public static string? CheckCustomerTags(
        PartnerCenter.PartnerCenterWriteOptions writes, Guid? tenantId, bool tenantAllowed, IReadOnlyList<string>? current, IReadOnlyList<string> desired,
        ManagedServiceLine line)
    {
        if (!writes.CustomerTags)
        {
            return $"{Code}: PartnerCenter:Writes:CustomerTags is off. Nothing was sent.";
        }
        if (writes.Mode != PartnerCenter.PartnerCenterWriteMode.Live)
        {
            return $"{Code}: Partner Center writes are {writes.Mode}, not Live. Nothing was sent.";
        }
        if (tenantId is null || !tenantAllowed)
        {
            return $"{Code}: the customer tenant is not in the write allowlist. Nothing was sent.";
        }
        if (current is null)
        {
            return $"{Code}: the customer's current tags were never read; writing them could remove tags. Nothing was sent.";
        }
        if (desired.Count > MaxCustomerTags || desired.Any(t => string.IsNullOrWhiteSpace(t) || t.Length > MaxCustomerTagLength))
        {
            return $"{Code}: Partner Center allows up to {MaxCustomerTags} tags of up to {MaxCustomerTagLength} characters. Nothing was sent.";
        }
        var changed = current.Except(desired, StringComparer.Ordinal).Concat(desired.Except(current, StringComparer.Ordinal));
        if (changed.Any(t => Marketplace.PlanTagParser.Parse(t) is not { } p || p.Line != line))
        {
            return $"{Code}: only the plan tags of {line} may change. Nothing was sent.";
        }
        if (desired.Count(t => Marketplace.PlanTagParser.Parse(t)?.Line == line) > 1)
        {
            return $"{Code}: a customer keeps at most one plan tag per technology. Nothing was sent.";
        }
        return null;
    }
}
