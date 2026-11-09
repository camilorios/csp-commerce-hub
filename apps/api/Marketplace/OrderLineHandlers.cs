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

    public static OrderUseCaseResult Conflict(string title) => new(OrderUseCaseOutcome.Conflict, Message: title);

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
            var unit = Pricing.UnitPriceUsd(item, prices.GetValueOrDefault(item.Id));
            line = new OrderLine { Kind = OrderLineKind.NewSubscription, CatalogItemId = item.Id, Quantity = quantity, UnitPriceUsd = unit, LineTotalUsd = unit * quantity };
        }
        else if (request.SubscriptionId is { } subscriptionId)
        {
            var sub = await db.CustomerSubscriptions.FirstOrDefaultAsync(s => s.Id == subscriptionId && s.OrganizationId == organizationId, ct);
            if (sub is null || sub.MissingFromSourceSince is not null || !string.Equals(sub.Status, "active", StringComparison.OrdinalIgnoreCase))
            {
                return OrderUseCaseResult.Invalid("subscriptionId", "Subscription not found or not active.");
            }
            if (sub.HasPlaceholderId)
            {
                // Just bought: Partner Center has not returned the subscription ID, so nothing can be sent for it yet.
                return OrderUseCaseResult.Invalid("subscriptionId",
                    "Microsoft has not listed this subscription yet (it can take up to 4 hours); try again once it is synced.",
                    NceRules.SubscriptionNotYetSyncedCode);
            }
            var item = await FindCatalogItemForSubscriptionAsync(db, sub, ct);
            if (item is null)
            {
                return OrderUseCaseResult.Invalid("subscriptionId", "No catalog item is mapped to this subscription's offer.");
            }
            if (order.Lines.Any(l => !l.IsDeleted && l.TargetSubscriptionId == sub.Id))
            {
                return OrderUseCaseResult.Conflict("This order already changes that subscription.");
            }
            if (request.Cancel)
            {
                // NCE pre-check (Partner Center's cancellationAllowedUntilDate, or purchase + 168 h for a portal purchase
                // not listed yet); re-validated against the live subscription at approval and provisioning.
                if (!(sub.CancelAllowedUntil > clock.GetUtcNow()))
                {
                    return OrderUseCaseResult.Invalid("cancel", "The NCE cancellation window has closed for this subscription.",
                        NceRules.CancellationWindowClosedCode);
                }
                var cancelUnit = Pricing.UnitPriceUsd(item, prices.GetValueOrDefault(item.Id));
                line = new OrderLine
                {
                    Kind = OrderLineKind.Cancellation,
                    CatalogItemId = item.Id,
                    TargetSubscriptionId = sub.Id,
                    Quantity = 0,
                    PreviousQuantity = sub.Quantity,
                    UnitPriceUsd = cancelUnit,
                    LineTotalUsd = -cancelUnit * sub.Quantity,
                };
            }
            else
            {
                var newQuantity = request.NewQuantity ?? 0;
                if (newQuantity == sub.Quantity || newQuantity < item.MinQuantity || newQuantity > item.MaxQuantity)
                {
                    return OrderUseCaseResult.Invalid("newQuantity", $"New quantity must differ from {sub.Quantity} and be between {item.MinQuantity} and {item.MaxQuantity}.");
                }
                // NCE pre-check: inside the general cancellation window any reduction is allowed; after it, only licenses
                // added recently (each with its own refundable window) can be removed, read live. Re-validated at provisioning.
                if (newQuantity < sub.Quantity && !(sub.CancellationAllowedUntilDate > clock.GetUtcNow()))
                {
                    var tenant = await db.Organizations.Where(o => o.Id == organizationId).Select(o => o.PartnerCenterTenantId).SingleAsync(ct);
                    if (!pcOptions.Value.Enabled || tenant is null)
                    {
                        return OrderUseCaseResult.Invalid("newQuantity", "Quantity reductions are only allowed within the subscription's cancellation window.");
                    }
                    var state = NceSubscriptionState.FromResource(
                        await partnerCenter.GetSubscriptionResourceAsync(tenant.Value, sub.PartnerCenterSubscriptionId, traceId, ct));
                    var reducible = NceRules.ReducibleQuantity(state, clock.GetUtcNow());
                    if (sub.Quantity - newQuantity > reducible)
                    {
                        return OrderUseCaseResult.Invalid("newQuantity", reducible == 0
                            ? "The cancellation window has closed and no recently added licenses can be removed."
                            : $"Only {reducible} recently added licenses can still be removed (minimum quantity {sub.Quantity - reducible}).");
                    }
                }
                var unit = Pricing.UnitPriceUsd(item, prices.GetValueOrDefault(item.Id));
                line = new OrderLine
                {
                    Kind = OrderLineKind.QuantityChange,
                    CatalogItemId = item.Id,
                    TargetSubscriptionId = sub.Id,
                    Quantity = newQuantity,
                    PreviousQuantity = sub.Quantity,
                    UnitPriceUsd = unit,
                    LineTotalUsd = unit * (newQuantity - sub.Quantity),
                };
            }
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
