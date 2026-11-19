using CspCommerce.Api.Domain;
using CspCommerce.Api.PartnerCenter;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.Marketplace;

public enum OrderUseCaseOutcome
{
    Ok,
    NotFound,
    Conflict,
    Invalid,
}

/// <summary>
/// Outcome of an order use case, independent of HTTP (Diagnóstico BE-08). <see cref="OrderEndpoints.ToResult"/> maps it to
/// the same responses the endpoints returned before the extraction: 200 with the order, 404, 409 ProblemDetails or a
/// 400 validation problem on one field.
/// </summary>
public sealed record OrderUseCaseResult(OrderUseCaseOutcome Outcome, Order? Order = null, string? Field = null, string? Message = null, string? Code = null)
{
    public static readonly OrderUseCaseResult NotFound = new(OrderUseCaseOutcome.NotFound);

    public static OrderUseCaseResult Ok(Order order) => new(OrderUseCaseOutcome.Ok, order);

    public static OrderUseCaseResult Conflict(string title, string? code = null) => new(OrderUseCaseOutcome.Conflict, Message: title, Code: code);

    public static OrderUseCaseResult Invalid(string field, string message, string? code = null) =>
        new(OrderUseCaseOutcome.Invalid, Field: field, Message: message, Code: code);
}

/// <summary>
/// Adds a line to the caller's draft: a new subscription, a quantity change or a cancellation of an existing one, with
/// the visibility, quantity and NCE window rules (Diagnóstico BE-08: extracted from <c>OrderEndpoints.AddLineAsync</c>
/// without changing behavior).
/// </summary>
public sealed class AddOrderLineHandler(
    AppDbContext db, ICurrentUser user, PricingService pricing, TimeProvider clock, IPartnerCenterClient partnerCenter,
    IOptions<PartnerCenterOptions> pcOptions)
{
    public async Task<OrderUseCaseResult> HandleAsync(Guid organizationId, Guid orderId, AddOrderLineRequest request, string traceId, CancellationToken ct)
    {
        if (await OrderEndpoints.MemberRoleAsync(db, organizationId, user, ct) is null)
        {
            return OrderUseCaseResult.NotFound;
        }
        var order = await OrderEndpoints.LoadAsync(db, organizationId, orderId, ct);
        if (order is null || OrderEndpoints.IsOtherUsersDraft(order, user))
        {
            return OrderUseCaseResult.NotFound;
        }
        if (order.Status != OrderStatus.Draft)
        {
            return OrderUseCaseResult.Conflict("Only draft orders can be edited.");
        }

        var prices = await pricing.CustomerPricesAsync(organizationId, ct);
        OrderLine line;
        if (request.CatalogItemId is { } itemId)
        {
            var item = await pricing.VisibleItems(organizationId).FirstOrDefaultAsync(i => i.Id == itemId, ct);
            if (item is null)
            {
                return OrderUseCaseResult.Invalid("catalogItemId", "Item not found or not available.");
            }
            if (item.IsQuoteOnly)
            {
                return OrderUseCaseResult.Invalid("catalogItemId", "This plan is priced per engagement; request a quote from your provider.");
            }
            var quantity = request.Quantity ?? 0;
            if (quantity < item.MinQuantity || quantity > item.MaxQuantity)
            {
                return OrderUseCaseResult.Invalid("quantity", $"Quantity must be between {item.MinQuantity} and {item.MaxQuantity}.");
            }
            // MANAGED-01/02: one managed-services plan per service line and customer; to change plan the partner ends the current
            // one first. The percentage and base are frozen on the line now (SnapshotItem below) and checked again at submission.
            if (item.Kind == CatalogItemKind.ManagedService && item.IsPercentPriced && item.ServiceLine is { } serviceLine &&
                await ManagedServicePlans.LineConflictAsync(db, organizationId, order.Id, null, serviceLine, ct) is { } taken)
            {
                return OrderUseCaseResult.Conflict(taken, ManagedServicePlans.LineTakenCode(serviceLine));
            }
            var unit = Pricing.UnitPriceUsd(item, prices.GetValueOrDefault(item.Id));
            line = new OrderLine { Kind = OrderLineKind.NewSubscription, CatalogItemId = item.Id, Quantity = quantity, UnitPriceUsd = unit, LineTotalUsd = unit * quantity };
        }
        else if (request.SubscriptionId is { } subscriptionId)
        {
            var built = await BuildSubscriptionLineAsync(organizationId, order, subscriptionId, request.NewQuantity, request.Cancel, traceId, ct);
            if (built.Error is { } error)
            {
                return error;
            }
            line = built.Line!;
        }
        else
        {
            return OrderUseCaseResult.Invalid("line", "Provide catalogItemId + quantity, subscriptionId + newQuantity, or subscriptionId + cancel.");
        }

        line.OrderId = order.Id;
        line.SnapshotItem(await db.CatalogItems.AsNoTracking().SingleAsync(i => i.Id == line.CatalogItemId, ct));
        db.OrderLines.Add(line); // explicit Add: a preset Guid key would otherwise be treated as an existing row
        order.TotalUsd = order.Lines.Where(l => !l.IsDeleted).Sum(l => l.LineTotalUsd);
        await db.SaveChangesAsync(ct);
        return OrderUseCaseResult.Ok(order);
    }

    /// <summary>
    /// The quantity change or cancellation line of an existing subscription, with the NCE rules (SUBS-NEW-01, SUBS-QTY-01):
    /// active and synced subscription, a license offer, no other open change, the plan's quantity range (at least 1),
    /// and reductions or cancellations only within the portal's window. Shared by the cart and by "Mis suscripciones".
    /// </summary>
    internal async Task<(OrderLine? Line, OrderUseCaseResult? Error)> BuildSubscriptionLineAsync(
        Guid organizationId, Order order, Guid subscriptionId, int? requestedQuantity, bool cancel, string traceId, CancellationToken ct)
    {
        var sub = await db.CustomerSubscriptions.FirstOrDefaultAsync(s => s.Id == subscriptionId && s.OrganizationId == organizationId, ct);
        if (sub is null || !SubscriptionChangeRules.IsActive(sub))
        {
            return (null, OrderUseCaseResult.Invalid("subscriptionId", "Subscription not found or not active.",
                sub is null ? null : NceRules.QuantityNotActiveCode));
        }
        if (sub.HasPlaceholderId)
        {
            // Just bought: Partner Center has not returned the subscription ID, so nothing can be sent for it yet.
            return (null, OrderUseCaseResult.Invalid("subscriptionId",
                "Microsoft has not listed this subscription yet (it can take up to 4 hours); try again once it is synced.",
                NceRules.SubscriptionNotYetSyncedCode));
        }
        var item = await FindCatalogItemForSubscriptionAsync(db, sub, ct);
        if (item is null)
        {
            return (null, OrderUseCaseResult.Invalid("subscriptionId", "No catalog item is mapped to this subscription's offer.",
                cancel ? null : NceRules.QuantityNotSupportedCode));
        }
        if (order.Lines.Any(l => !l.IsDeleted && l.TargetSubscriptionId == sub.Id))
        {
            return (null, OrderUseCaseResult.Conflict("This order already changes that subscription.", NceRules.QuantityChangePendingCode));
        }
        if (await SubscriptionChangeRules.HasPendingChangeAsync(db, sub.Id, order.Id, ct))
        {
            return (null, OrderUseCaseResult.Conflict(
                "Another change of this subscription is still pending approval or being applied; wait until it finishes.",
                NceRules.QuantityChangePendingCode));
        }
        var now = clock.GetUtcNow();
        var prices = await pricing.CustomerPricesAsync(organizationId, ct);
        var unit = Pricing.UnitPriceUsd(item, prices.GetValueOrDefault(item.Id));
        if (cancel)
        {
            // NCE pre-check (the portal's window: Partner Center's cancellationAllowedUntilDate − margin, or purchase + 144 h);
            // re-validated at submission, approval and against the live subscription at provisioning.
            if (!(sub.CancelAllowedUntil(pcOptions.Value.Writes.CancellationWindow) > now))
            {
                return (null, OrderUseCaseResult.Invalid("cancel", "The NCE cancellation window has closed for this subscription.",
                    NceRules.CancellationWindowClosedCode));
            }
            return (new OrderLine
            {
                Kind = OrderLineKind.Cancellation,
                CatalogItemId = item.Id,
                TargetSubscriptionId = sub.Id,
                Quantity = 0,
                PreviousQuantity = sub.Quantity,
                UnitPriceUsd = unit,
                LineTotalUsd = -unit * sub.Quantity,
            }, null);
        }

        if (!SubscriptionChangeRules.SupportsQuantity(sub, item))
        {
            return (null, OrderUseCaseResult.Invalid("newQuantity", "The licenses of this subscription cannot be changed in the portal.",
                NceRules.QuantityNotSupportedCode));
        }
        if (sub.IsTrial)
        {
            return (null, OrderUseCaseResult.Invalid("newQuantity", "Trial subscriptions cannot change quantity.", NceRules.QuantityNotActiveCode));
        }
        var newQuantity = requestedQuantity ?? 0;
        var range = $"New quantity must differ from {sub.Quantity} and be between {Math.Max(1, item.MinQuantity)} and {item.MaxQuantity}.";
        if (newQuantity == sub.Quantity)
        {
            return (null, OrderUseCaseResult.Invalid("newQuantity", range, NceRules.QuantityUnchangedCode));
        }
        if (newQuantity < 1 || newQuantity < item.MinQuantity)
        {
            // Bringing a subscription to 0 is a cancellation (Cancelar), with its own window and confirmation.
            return (null, OrderUseCaseResult.Invalid("newQuantity", range, NceRules.QuantityBelowMinimumCode));
        }
        if (newQuantity > item.MaxQuantity)
        {
            return (null, OrderUseCaseResult.Invalid("newQuantity", range, NceRules.QuantityAboveMaximumCode));
        }
        // NCE pre-check: inside the portal's window any reduction is allowed; after it, only licenses added recently (each
        // with its own refundable window, minus the same margin) can be removed, read live. Re-validated at approval and
        // provisioning.
        if (newQuantity < sub.Quantity &&
            await SubscriptionChangeRules.ReductionRefusalAsync(db, partnerCenter, pcOptions.Value, sub, sub.Quantity - newQuantity, now, traceId, ct) is { } refusal)
        {
            return (null, OrderUseCaseResult.Invalid("newQuantity", refusal.Message, refusal.Code));
        }
        return (new OrderLine
        {
            Kind = OrderLineKind.QuantityChange,
            CatalogItemId = item.Id,
            TargetSubscriptionId = sub.Id,
            Quantity = newQuantity,
            PreviousQuantity = sub.Quantity,
            UnitPriceUsd = unit,
            LineTotalUsd = unit * (newQuantity - sub.Quantity),
        }, null);
    }

    /// <summary>Catalog item of a subscription's exact offer (offer IDs are "{productId}:{skuId}:{availabilityId}"): product, SKU and availability or term/billing cycle.</summary>
    internal static async Task<CatalogItem?> FindCatalogItemForSubscriptionAsync(AppDbContext db, CustomerSubscription sub, CancellationToken ct)
    {
        var parts = sub.OfferId?.Split(':') ?? [];
        if (parts.Length < 2)
        {
            return null;
        }
        var sameSku = await db.CatalogItems.Where(i => i.PartnerCenterProductId == parts[0] && i.PartnerCenterSkuId == parts[1]).ToListAsync(ct);
        return Billing.Rebilling.ResolveItem(sameSku, parts.Length > 2 ? parts[2] : null, sub.TermDuration, sub.BillingCycle);
    }
}

/// <summary>Removes a line from the caller's draft (Diagnóstico BE-08).</summary>
public sealed class RemoveOrderLineHandler(AppDbContext db, ICurrentUser user)
{
    public async Task<OrderUseCaseResult> HandleAsync(Guid organizationId, Guid orderId, Guid lineId, CancellationToken ct)
    {
        if (await OrderEndpoints.MemberRoleAsync(db, organizationId, user, ct) is null)
        {
            return OrderUseCaseResult.NotFound;
        }
        var order = await OrderEndpoints.LoadAsync(db, organizationId, orderId, ct);
        var line = order?.Lines.FirstOrDefault(l => l.Id == lineId && !l.IsDeleted);
        if (order is null || line is null || OrderEndpoints.IsOtherUsersDraft(order, user))
        {
            return OrderUseCaseResult.NotFound;
        }
        if (order.Status != OrderStatus.Draft)
        {
            return OrderUseCaseResult.Conflict("Only draft orders can be edited.");
        }
        db.OrderLines.Remove(line);
        order.TotalUsd = order.Lines.Where(l => l != line && !l.IsDeleted).Sum(l => l.LineTotalUsd);
        await db.SaveChangesAsync(ct);
        return OrderUseCaseResult.Ok(await OrderEndpoints.LoadAsync(db, organizationId, orderId, ct) ?? order);
    }
}

/// <summary>Changes the quantity of a new-subscription line in the caller's draft (Diagnóstico UX-04, BE-08).</summary>
public sealed class UpdateOrderLineHandler(AppDbContext db, ICurrentUser user)
{
    public async Task<OrderUseCaseResult> HandleAsync(Guid organizationId, Guid orderId, Guid lineId, UpdateOrderLineRequest request, CancellationToken ct)
    {
        if (await OrderEndpoints.MemberRoleAsync(db, organizationId, user, ct) is null)
        {
            return OrderUseCaseResult.NotFound;
        }
        var order = await OrderEndpoints.LoadAsync(db, organizationId, orderId, ct);
        var line = order?.Lines.FirstOrDefault(l => l.Id == lineId && !l.IsDeleted);
        if (order is null || line is null || OrderEndpoints.IsOtherUsersDraft(order, user))
        {
            return OrderUseCaseResult.NotFound;
        }
        if (order.Status != OrderStatus.Draft)
        {
            return OrderUseCaseResult.Conflict("Only draft orders can be edited.");
        }
        if (line.Kind != OrderLineKind.NewSubscription)
        {
            return OrderUseCaseResult.Invalid("quantity", "Only new purchases can change quantity in the cart; remove the line and request the change again.");
        }
        var item = await db.CatalogItems.AsNoTracking().SingleAsync(i => i.Id == line.CatalogItemId, ct);
        if (request.Quantity < item.MinQuantity || request.Quantity > item.MaxQuantity)
        {
            return OrderUseCaseResult.Invalid("quantity", $"Quantity must be between {item.MinQuantity} and {item.MaxQuantity}.");
        }
        line.Quantity = request.Quantity;
        line.LineTotalUsd = line.UnitPriceUsd * request.Quantity;
        order.TotalUsd = order.Lines.Where(l => !l.IsDeleted).Sum(l => l.LineTotalUsd);
        await db.SaveChangesAsync(ct);
        return OrderUseCaseResult.Ok(order);
    }
}
