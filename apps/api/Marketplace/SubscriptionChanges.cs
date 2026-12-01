using CspCommerce.Api.Domain;
using CspCommerce.Api.PartnerCenter;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.Marketplace;

/// <summary>Change of licenses requested from "Mis suscripciones" (SUBS-QTY-01).</summary>
/// <param name="NewQuantity">The new total quantity (at least 1; Cancelar removes the subscription).</param>
/// <param name="AcceptPurchaseTerms">Required for increases: billing, term, licenses and the 6-day window, as in the cart.</param>
public sealed record SubscriptionQuantityChangeRequest(int NewQuantity, bool AcceptPurchaseTerms = false);

/// <summary>State of the latest license change of a subscription, as shown on its card.</summary>
public enum SubscriptionChangeState
{
    /// <summary>Waiting for the customer admin's or the partner's approval.</summary>
    PendingApproval,

    /// <summary>Approved and being applied in Partner Center (or approved and waiting for manual provisioning).</summary>
    Applying,

    /// <summary>Partner Center applied it.</summary>
    Applied,

    /// <summary>Rejected, failed in Partner Center or awaiting reconciliation; <c>code</c> says which.</summary>
    Failed,
}

/// <param name="Code">For <see cref="SubscriptionChangeState.Failed"/>: subscription-quantity-apply-failed, -needs-reconciliation or -rejected.</param>
public sealed record SubscriptionQuantityChangeDto(
    Guid OrderId, string OrderNumber, OrderStatus OrderStatus, int PreviousQuantity, int NewQuantity,
    SubscriptionChangeState State, string? Code, DateTimeOffset RequestedAt);

/// <summary>
/// The rules shared by every license change of an existing subscription (SUBS-QTY-01), whether it is requested from the
/// cart (an order line) or from "Mis suscripciones" (a one-line order submitted at once). Both produce the same
/// <see cref="OrderLineKind.QuantityChange"/> line, approved and applied through the same provisioning path.
/// </summary>
public static class SubscriptionChangeRules
{
    /// <summary>Orders whose change of a subscription is still open: another change would race with it.</summary>
    internal static readonly OrderStatus[] OpenStatuses =
        [OrderStatus.PendingCustomerApproval, OrderStatus.PendingPartnerReview, OrderStatus.Approved, OrderStatus.Provisioning];

    /// <summary>
    /// Licenses can be changed only on term license subscriptions mapped to a license catalog item: not Azure plan
    /// (consumption), not the partner's own services, not offers without a term.
    /// </summary>
    public static bool SupportsQuantity(CustomerSubscription sub, CatalogItem? item) =>
        item is not null &&
        item.Kind is CatalogItemKind.Microsoft365License or CatalogItemKind.Software &&
        !string.IsNullOrWhiteSpace(item.TermDuration) &&
        !string.Equals(sub.ProductType, "Azure", StringComparison.OrdinalIgnoreCase);

    public static bool IsActive(CustomerSubscription sub) =>
        sub.MissingFromSourceSince is null && string.Equals(sub.Status, "active", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether a change of the subscription is still open in another order (pending approval, approved, being applied,
    /// accepted asynchronously by Partner Center but not reflected yet, or awaiting reconciliation).
    /// </summary>
    public static async Task<bool> HasPendingChangeAsync(AppDbContext db, Guid subscriptionId, Guid? exceptOrderId, CancellationToken ct)
    {
        var lines = await db.OrderLines.AsNoTracking()
            .Where(l => l.TargetSubscriptionId == subscriptionId && l.OrderId != exceptOrderId)
            .Join(db.Orders.AsNoTracking(), l => l.OrderId, o => o.Id, (l, o) => new { l.Id, l.Quantity, l.Kind, o.Status })
            .Where(x => x.Status != OrderStatus.Draft && x.Status != OrderStatus.Rejected && x.Status != OrderStatus.Cancelled)
            .ToListAsync(ct);
        if (lines.Any(l => OpenStatuses.Contains(l.Status)))
        {
            return true;
        }
        var settled = lines.Select(l => l.Id).ToList();
        if (settled.Count == 0)
        {
            return false;
        }
        var ops = await db.ProvisioningOperations.AsNoTracking()
            .Where(p => settled.Contains(p.OrderLineId) && p.Mode == ProvisioningMode.Live).ToListAsync(ct);
        var quantity = await db.CustomerSubscriptions.AsNoTracking().Where(s => s.Id == subscriptionId).Select(s => s.Quantity).SingleAsync(ct);
        foreach (var line in lines)
        {
            var latest = ops.Where(p => p.OrderLineId == line.Id).OrderByDescending(p => p.CreatedAt).FirstOrDefault();
            if (latest?.Status is ProvisioningStatus.NeedsReconciliation or ProvisioningStatus.Pending or ProvisioningStatus.InProgress)
            {
                return true;
            }
            // 202 from Partner Center: applied asynchronously and not reflected locally until the next read.
            if (latest?.Status == ProvisioningStatus.Accepted && line.Kind == OrderLineKind.QuantityChange && quantity != line.Quantity)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Whether removing <paramref name="reduction"/> licenses is allowed now: always inside the portal's window
    /// (<see cref="CustomerSubscription.CancelAllowedUntil"/>, 6 days); after it, only licenses added recently that are
    /// still refundable (each with its own window, minus the same margin), read live from Partner Center.
    /// Returns null when allowed; otherwise the refusal (code and English message).
    /// </summary>
    public static async Task<(string Code, string Message)?> ReductionRefusalAsync(
        AppDbContext db, IPartnerCenterClient partnerCenter, PartnerCenterOptions options, CustomerSubscription sub, int reduction,
        DateTimeOffset now, string traceId, CancellationToken ct)
    {
        var window = options.Writes.CancellationWindow;
        if (reduction <= 0 || sub.CancelAllowedUntil(window) > now)
        {
            return null;
        }
        var tenant = await db.Organizations.Where(o => o.Id == sub.OrganizationId).Select(o => o.PartnerCenterTenantId).SingleAsync(ct);
        if (!options.Enabled || tenant is null)
        {
            return (NceRules.QuantityWindowClosedCode, "Quantity reductions are only allowed within the subscription's cancellation window.");
        }
        int reducible;
        try
        {
            var state = NceSubscriptionState.FromResource(
                await partnerCenter.GetSubscriptionResourceAsync(tenant.Value, sub.PartnerCenterSubscriptionId, traceId, ct));
            reducible = NceRules.ReducibleQuantity(state, now, CancellationWindow.Margin(window));
        }
        catch (Exception ex) when (ex is PartnerCenterException or HttpRequestException)
        {
            return (NceRules.QuantityVerificationFailedCode,
                "Partner Center could not be read to confirm which licenses can still be removed; nothing was changed. Try again later.");
        }
        if (reduction > reducible)
        {
            return (NceRules.QuantityWindowClosedCode, reducible == 0
                ? "The cancellation window has closed and no recently added licenses can be removed."
                : $"Only {reducible} recently added licenses can still be removed (minimum quantity {sub.Quantity - reducible}).");
        }
        return null;
    }

    /// <summary>
    /// SUBS-NEW-01 / SUBS-QTY-01: cancellations and reductions can only move forward while the portal's window is open
    /// (6 days, or for reductions the licenses still refundable). Checked when the order is submitted and approved (and
    /// again on the live subscription when it is provisioned), so a request approved too late is refused with a stable
    /// code instead of failing in Partner Center. Null when every line may proceed; otherwise the 409 to return.
    /// </summary>
    public static async Task<IResult?> WindowClosedAsync(
        AppDbContext db, IPartnerCenterClient partnerCenter, PartnerCenterOptions options, Order order, DateTimeOffset now, string traceId,
        CancellationToken ct)
    {
        var lines = order.Lines.Where(l => !l.IsDeleted && l.TargetSubscriptionId != null &&
            (l.Kind == OrderLineKind.Cancellation || (l.Kind == OrderLineKind.QuantityChange && l.Quantity < (l.PreviousQuantity ?? 0)))).ToList();
        if (lines.Count == 0)
        {
            return null;
        }
        var targets = lines.Select(l => l.TargetSubscriptionId!.Value).ToList();
        var subs = await db.CustomerSubscriptions.AsNoTracking().Where(s => targets.Contains(s.Id)).ToDictionaryAsync(s => s.Id, ct);
        var window = options.Writes.CancellationWindow;
        foreach (var line in lines)
        {
            if (!subs.TryGetValue(line.TargetSubscriptionId!.Value, out var sub))
            {
                continue;
            }
            var name = sub.FriendlyName ?? sub.OfferName ?? "a subscription";
            if (line.Kind == OrderLineKind.Cancellation)
            {
                if (!(sub.CancelAllowedUntil(window) > now))
                {
                    return Problem($"The cancellation window of {name} closed; the cancellation can no longer be applied. Remove it from the order.",
                        NceRules.CancellationWindowClosedCode);
                }
                continue;
            }
            var reduction = (line.PreviousQuantity ?? sub.Quantity) - line.Quantity;
            if (await ReductionRefusalAsync(db, partnerCenter, options, sub, reduction, now, traceId, ct) is { } refusal)
            {
                return Problem($"The license reduction of {name} can no longer be applied: {refusal.Message}", refusal.Code);
            }
        }
        return null;
    }

    private static IResult Problem(string title, string code) => Results.Problem(statusCode: StatusCodes.Status409Conflict, title: title,
        extensions: new Dictionary<string, object?> { ["code"] = code });

    /// <summary>
    /// Latest license change of each subscription for the card: open changes always, settled ones (applied, failed,
    /// rejected) for <see cref="SettledVisibleFor"/> after they were requested.
    /// </summary>
    public static async Task<Dictionary<Guid, SubscriptionQuantityChangeDto>> LatestChangesAsync(
        AppDbContext db, Guid organizationId, IReadOnlyDictionary<Guid, int> quantities, DateTimeOffset now, CancellationToken ct)
    {
        var since = now - SettledVisibleFor;
        var rows = await db.OrderLines.AsNoTracking()
            .Where(l => l.Kind == OrderLineKind.QuantityChange && l.TargetSubscriptionId != null)
            .Join(db.Orders.AsNoTracking(), l => l.OrderId, o => o.Id, (l, o) => new { Line = l, Order = o })
            .Where(x => x.Order.OrganizationId == organizationId && x.Order.Status != OrderStatus.Draft && x.Order.Status != OrderStatus.Cancelled)
            .ToListAsync(ct);
        // In memory: DateTimeOffset comparisons are not portable to SQLite.
        rows = rows.Where(x => OpenStatuses.Contains(x.Order.Status) || (x.Order.SubmittedAt ?? x.Order.CreatedAt) >= since).ToList();
        if (rows.Count == 0)
        {
            return [];
        }
        var lineIds = rows.Select(r => r.Line.Id).ToList();
        var ops = (await db.ProvisioningOperations.AsNoTracking()
            .Where(p => lineIds.Contains(p.OrderLineId) && p.Mode == ProvisioningMode.Live).ToListAsync(ct))
            .ToLookup(p => p.OrderLineId);
        var result = new Dictionary<Guid, SubscriptionQuantityChangeDto>();
        foreach (var group in rows.GroupBy(r => r.Line.TargetSubscriptionId!.Value))
        {
            var latest = group.OrderByDescending(r => r.Order.SubmittedAt ?? r.Order.CreatedAt).First();
            var op = ops[latest.Line.Id].OrderByDescending(p => p.CreatedAt).FirstOrDefault();
            var (state, code) = StateOf(latest.Order.Status, op?.Status, latest.Line.Quantity, quantities.GetValueOrDefault(group.Key));
            result[group.Key] = new SubscriptionQuantityChangeDto(latest.Order.Id, latest.Order.Number, latest.Order.Status,
                latest.Line.PreviousQuantity ?? 0, latest.Line.Quantity, state, code, latest.Order.SubmittedAt ?? latest.Order.CreatedAt);
        }
        return result;
    }

    /// <summary>How long an applied, failed or rejected change keeps showing on the subscription card.</summary>
    public static readonly TimeSpan SettledVisibleFor = TimeSpan.FromDays(7);

    internal static (SubscriptionChangeState State, string? Code) StateOf(OrderStatus order, ProvisioningStatus? op, int requested, int current) =>
        (order, op) switch
        {
            (OrderStatus.PendingCustomerApproval or OrderStatus.PendingPartnerReview, _) => (SubscriptionChangeState.PendingApproval, null),
            (OrderStatus.Rejected, _) => (SubscriptionChangeState.Failed, NceRules.QuantityRejectedCode),
            (_, ProvisioningStatus.NeedsReconciliation) => (SubscriptionChangeState.Failed, NceRules.QuantityNeedsReconciliationCode),
            (_, ProvisioningStatus.Failed) => (SubscriptionChangeState.Failed, NceRules.QuantityApplyFailedCode),
            (_, ProvisioningStatus.Succeeded) => (SubscriptionChangeState.Applied, null),
            // 202: Partner Center finishes it asynchronously; applied once the subscription shows the new quantity.
            (_, ProvisioningStatus.Accepted) => current == requested ? (SubscriptionChangeState.Applied, null) : (SubscriptionChangeState.Applying, null),
            (OrderStatus.ProvisioningFailed, _) => (SubscriptionChangeState.Failed, NceRules.QuantityApplyFailedCode),
            (OrderStatus.Provisioned, _) => (SubscriptionChangeState.Applied, null),
            _ => (SubscriptionChangeState.Applying, null),
        };
}

/// <summary>
/// SUBS-QTY-01: "Mis suscripciones" changes the licenses of an existing subscription. Reuses the order flow: one
/// <see cref="OrderLineKind.QuantityChange"/> line built with the cart's rules (<see cref="AddOrderLineHandler"/>) in a new
/// order that is submitted at once (the customer admin's own request goes straight to the partner; a user's waits for
/// an admin). The partner's approval applies it in Partner Center through the same automatic provisioning and guards
/// as any order (ProvisioningGate, allowlist, cutoff, idempotency, NeedsReconciliation). Increases require the purchase
/// conditions; reductions are only allowed within the portal's window.
/// </summary>
public sealed class SubscriptionQuantityChangeHandler(
    AppDbContext db, ICurrentUser user, PricingService pricing, TimeProvider clock, AddOrderLineHandler lines,
    IOptions<PartnerCenterOptions> pcOptions, Provisioning.ProvisioningQueue queue, Operations.AppInstance instance, IHttpContextAccessor http,
    Provisioning.IPartnerCenterWriteAllowlist allowlist)
{
    public Task<OrderUseCaseResult> HandleAsync(Guid organizationId, Guid subscriptionId, SubscriptionQuantityChangeRequest request, string traceId, CancellationToken ct) =>
        HandleAsync(organizationId, subscriptionId, request, cancel: false, traceId, ct);

    /// <summary>
    /// SYNC-ONLINE-01: a cancellation confirmed from "Mis suscripciones" as its own request (like a license change), so with
    /// self-service direct execution it is applied right away instead of going through the cart.
    /// </summary>
    public Task<OrderUseCaseResult> CancelAsync(Guid organizationId, Guid subscriptionId, string traceId, CancellationToken ct) =>
        HandleAsync(organizationId, subscriptionId, new SubscriptionQuantityChangeRequest(0), cancel: true, traceId, ct);

    private async Task<OrderUseCaseResult> HandleAsync(
        Guid organizationId, Guid subscriptionId, SubscriptionQuantityChangeRequest request, bool cancel, string traceId, CancellationToken ct)
    {
        var role = await OrderEndpoints.MemberRoleAsync(db, organizationId, user, ct);
        if (role is null)
        {
            return OrderUseCaseResult.NotFound;
        }
        var order = new Order { OrganizationId = organizationId, Number = OrderEndpoints.NewOrderNumber(clock) };
        var built = await lines.BuildSubscriptionLineAsync(organizationId, order, subscriptionId, cancel ? null : request.NewQuantity, cancel, traceId, ct);
        if (built.Error is { } error)
        {
            return error;
        }
        var line = built.Line!;
        line.OrderId = order.Id;
        line.SnapshotItem(await db.CatalogItems.AsNoTracking().SingleAsync(i => i.Id == line.CatalogItemId, ct));
        order.Lines.Add(line);
        order.TotalUsd = line.LineTotalUsd;

        var now = clock.GetUtcNow();
        if (PurchaseTerms.AreRequired(order))
        {
            if (!request.AcceptPurchaseTerms)
            {
                return OrderUseCaseResult.Invalid("acceptPurchaseTerms",
                    "Accept the purchase conditions (billing, term, licenses and the 6-day cancellation window) to add licenses.",
                    NceRules.PurchaseTermsRequiredCode);
            }
            order.PurchaseTermsAcceptedAt = now;
            order.PurchaseTermsAcceptedBy = user.ObjectId;
            order.PurchaseTermsVersion = PurchaseTerms.Version;
        }
        var rate = await pricing.CurrentLocalRateAsync(ct);
        order.ExchangeRateUsed = rate?.Rate;
        order.ExchangeRateDate = rate?.EffectiveDate;
        order.LocalCurrency = rate?.ToCurrency;
        order.TotalLocal = rate is null ? null : Pricing.ToLocal(order.TotalUsd, rate);

        // Submitted in the same save: never a draft, so it does not collide with the user's cart (one draft per user).
        order.Submit(user.ObjectId!.Value, role == OrganizationRole.CustomerAdmin, now);
        db.Orders.Add(order);
        if (http.HttpContext is { } context)
        {
            await ChangeLog.AddRequestedAsync(db, ChangeLogActor.FromHttp(context, user, ChangeSource.SelfServicePortal), order, now, ct);
        }
        // SYNC-ONLINE-01: a customer admin's confirmation executes it directly when self-service direct execution is on.
        var decision = role == OrganizationRole.CustomerAdmin
            ? await Provisioning.SelfServiceExecution.DecideAsync(db, pcOptions.Value, allowlist, order, now, ct)
            : Provisioning.SelfServiceDecision.NotApplicable;
        var staged = Provisioning.SelfServiceExecution.Apply(db, order, decision, [], user.ObjectId!.Value, instance.Id, now);
        await db.SaveChangesAsync(ct);
        if (staged)
        {
            await queue.EnqueueAsync(order.Id, ProvisioningMode.Live, ct);
        }
        return OrderUseCaseResult.Ok(order);
    }
}

public static class SubscriptionChangeEndpoints
{
    public static IEndpointRouteBuilder MapSubscriptionChangeEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/organizations/{organizationId:guid}/subscriptions/{subscriptionId:guid}/quantity-change", ChangeQuantityAsync)
            .Produces<OrderDto>().WithTags("Subscriptions");
        app.MapPost("/api/v1/organizations/{organizationId:guid}/subscriptions/{subscriptionId:guid}/cancellation", CancelSubscriptionAsync)
            .Produces<OrderDto>().WithTags("Subscriptions");
        return app;
    }

    /// <summary>SYNC-ONLINE-01: requests the cancellation of a subscription as its own order; answers with the submitted order.</summary>
    private static async Task<IResult> CancelSubscriptionAsync(
        Guid organizationId, Guid subscriptionId, SubscriptionQuantityChangeHandler handler, HttpContext http, CancellationToken ct) =>
        OrderEndpoints.ToResult(await handler.CancelAsync(organizationId, subscriptionId, http.TraceIdentifier, ct));

    /// <summary>SUBS-QTY-01: requests a new license quantity for a subscription; answers with the submitted order.</summary>
    private static async Task<IResult> ChangeQuantityAsync(
        Guid organizationId, Guid subscriptionId, SubscriptionQuantityChangeRequest request, SubscriptionQuantityChangeHandler handler,
        HttpContext http, CancellationToken ct) =>
        OrderEndpoints.ToResult(await handler.HandleAsync(organizationId, subscriptionId, request, http.TraceIdentifier, ct));
}
