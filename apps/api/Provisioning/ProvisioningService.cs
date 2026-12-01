using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Marketplace;
using CspCommerce.Api.PartnerCenter;
using CspCommerce.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.Provisioning;

/// <summary>
/// Executes the provisioning operations of an approved order against Partner Center.
/// Dry run validates and records the exact payloads without sending them; live mode sends them, protected by the
/// write guard (mode + tenant allowlist), stable request IDs and persisted cart IDs.
/// </summary>
public sealed class ProvisioningService(
    IPartnerCenterClient client,
    IOptions<PartnerCenterOptions> options,
    TimeProvider clock,
    ILogger<ProvisioningService> logger,
    PartnerCenterSyncService sync,
    IOptions<ManagedServicesOptions> managedServices,
    PlanTagService planTags)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task RunAsync(AppDbContext db, Guid orderId, ProvisioningMode mode, CancellationToken ct)
    {
        try
        {
            await RunCoreAsync(db, orderId, mode, ct);
        }
        catch (ProvisioningClaimLostException)
        {
            // Another runner owns this order's work and finishes it (including the order status).
        }
    }

    private async Task RunCoreAsync(AppDbContext db, Guid orderId, ProvisioningMode mode, CancellationToken ct)
    {
        var order = await db.Orders.Include(o => o.Lines).SingleAsync(o => o.Id == orderId, ct);
        var org = await db.Organizations.SingleAsync(o => o.Id == order.OrganizationId, ct);
        var tenantId = org.PartnerCenterTenantId
            ?? throw new InvalidOperationException("Organization is not linked to a Partner Center customer.");
        var correlationId = orderId.ToString();

        var operations = await db.ProvisioningOperations
            .Where(p => p.OrderId == orderId && p.Mode == mode &&
                        (p.Status == ProvisioningStatus.Pending || p.Status == ProvisioningStatus.InProgress))
            .ToListAsync(ct);

        // QTY-REJECT-01: a rejected, withdrawn or never approved order sends nothing, whatever operations it may have.
        // PROV-AUTO-03: a cancellation approved only by the customer's confirmation must still be within the threshold now.
        var selfServiceMayCancel = await SelfServiceExecution.CancellationsWithinThresholdAsync(db, options.Value.Writes, order, ct);
        if (ProvisioningWriteGuard.CheckOrder(order, selfServiceMayCancel) is { } refused)
        {
            foreach (var op in operations)
            {
                Finish(op, op.Status == ProvisioningStatus.InProgress && op.Kind != OrderLineKind.NewSubscription
                    ? ProvisioningStatus.NeedsReconciliation : ProvisioningStatus.Failed, refused);
            }
            await db.SaveChangesAsync(ct);
            logger.LogWarning("Provisioning of order {OrderId} refused by the write guard: {Reason}", orderId, refused);
            return;
        }

        foreach (var op in operations.OrderBy(p => p.CreatedAt))
        {
            var line = order.Lines.Single(l => l.Id == op.OrderLineId);
            await ExecuteAsync(db, op, line, tenantId, correlationId, ct);
        }

        if (mode == ProvisioningMode.Live && order.Status == OrderStatus.Provisioning)
        {
            await CompleteOrderIfDoneAsync(db, order, ct);
            await db.SaveChangesAsync(ct);
        }
    }

    private async Task ExecuteAsync(AppDbContext db, ProvisioningOperation op, OrderLine line, Guid tenantId, string correlationId, CancellationToken ct)
    {
        // A PATCH that was in flight when the process stopped has an unknown outcome: never resend it blindly.
        if (op.Status == ProvisioningStatus.InProgress && op.Mode == ProvisioningMode.Live && op.Kind != OrderLineKind.NewSubscription)
        {
            Finish(op, ProvisioningStatus.NeedsReconciliation, "Interrupted while the change was in flight; verify the subscription in Partner Center before retrying.");
            await db.SaveChangesAsync(ct);
            return;
        }

        // QTY-REJECT-01: the operation must do exactly what its line says.
        if (ProvisioningWriteGuard.CheckOperation(op, line) is { } mismatch)
        {
            Finish(op, ProvisioningStatus.Failed, mismatch);
            await db.SaveChangesAsync(ct);
            return;
        }

        // PROV-AUTO-02: when this line was already attempted (a retry, a restart, a duplicate queue message), Partner
        // Center may hold the purchase even though no result was recorded here: it is checked before buying again.
        DateTimeOffset? priorAttemptSince = null;
        if (op.Mode == ProvisioningMode.Live && op.Kind == OrderLineKind.NewSubscription)
        {
            // In memory: DateTimeOffset aggregates are not portable to SQLite.
            var starts = await db.ProvisioningOperations.AsNoTracking()
                .Where(p => p.OrderLineId == op.OrderLineId && p.Mode == ProvisioningMode.Live && p.StartedAt != null)
                .Select(p => p.StartedAt).ToListAsync(ct);
            priorAttemptSince = starts.Min();
        }

        op.Status = ProvisioningStatus.InProgress;
        op.Attempts++;
        op.StartedAt ??= clock.GetUtcNow();
        try
        {
            // Claiming is optimistic (concurrency stamp): if another runner (a duplicate message, another replica) took
            // the operation first, this one stops instead of sending the write a second time.
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            logger.LogWarning("Provisioning operation {OperationId} was claimed by another runner; skipping", op.Id);
            db.ChangeTracker.Clear();
            throw new ProvisioningClaimLostException(op.Id);
        }

        try
        {
            switch (op.Kind)
            {
                case OrderLineKind.NewSubscription:
                    await PurchaseAsync(db, op, line, tenantId, correlationId, priorAttemptSince, ct);
                    break;
                case OrderLineKind.QuantityChange:
                case OrderLineKind.Cancellation:
                    await ChangeSubscriptionAsync(db, op, line, tenantId, correlationId, ct);
                    break;
            }
        }
        catch (PartnerCenterException ex)
        {
            // PROV-AVAIL-01: the code and Partner Center's description are kept (and logged), not only the status.
            var detail = PartnerCenterErrorDetail.From(ex, null);
            RecordPartnerCenterError(op, detail);
            Finish(op, ProvisioningStatus.Failed, detail.Summary(), ex.StatusCode is >= 400 and < 500 ? ProvisioningFailureCodes.PartnerCenterRejected : null);
        }
        catch (PartnerCenterWriteBlockedException ex)
        {
            Finish(op, ProvisioningStatus.Failed, ex.Message);
        }
        catch (HttpRequestException)
        {
            // Network failure: the write may or may not have been applied. A purchase can be retried safely because the
            // retry checks out the same cart (idempotent); a PATCH must be reconciled by a person first.
            Finish(op, op.Kind == OrderLineKind.NewSubscription ? ProvisioningStatus.Failed : ProvisioningStatus.NeedsReconciliation,
                op.Kind == OrderLineKind.NewSubscription
                    ? "Network error; outcome unknown. Retrying resumes the same cart."
                    : "Network error while the change was in flight; verify the subscription in Partner Center.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Anything else (e.g. the Partner Center token could not be obtained) must not leave the operation and the
            // order "in progress" forever (PROV-AUTO-01). A purchase can be retried (same cart); a change is reconciled.
            logger.LogError(ex, "Provisioning {Kind} for line {LineId} failed unexpectedly", op.Kind, op.OrderLineId);
            Finish(op, op.Kind == OrderLineKind.NewSubscription ? ProvisioningStatus.Failed : ProvisioningStatus.NeedsReconciliation,
                op.Kind == OrderLineKind.NewSubscription
                    ? $"Unexpected error ({ex.GetType().Name}) talking to Partner Center. Retrying resumes the same cart."
                    : $"Unexpected error ({ex.GetType().Name}) talking to Partner Center; verify the subscription before retrying.");
        }

        if (op.Mode == ProvisioningMode.Live)
        {
            await LogResultAsync(db, op, line, correlationId, ct);
        }
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Provisioning {Kind} ({Mode}) for line {LineId} finished with {Status}", op.Kind, op.Mode, op.OrderLineId, op.Status);
    }

    /// <summary>
    /// SYNC-ONLINE-01: the change log entries of a live write's outcome, saved with the operation. CHANGELOG-APPLIED-01: a write
    /// Microsoft answered is "Enviado a Microsoft" with the requested quantity; when the read right after it already shows the
    /// result, its "Aplicado" row follows in the same save (otherwise the reconciler or a sync adds it later).
    /// </summary>
    private async Task LogResultAsync(AppDbContext db, ProvisioningOperation op, OrderLine line, string correlationId, CancellationToken ct)
    {
        try
        {
            var sub = line.TargetSubscriptionId is { } target
                ? db.CustomerSubscriptions.Local.FirstOrDefault(s => s.Id == target) ?? await db.CustomerSubscriptions.FirstOrDefaultAsync(s => s.Id == target, ct)
                : db.CustomerSubscriptions.Local.FirstOrDefault(s => s.SourceOrderLineId == line.Id);
            var now = clock.GetUtcNow();
            if (_deliveredOutsideMicrosoft)
            {
                // The partner's own service: nothing is sent to Microsoft, it is applied as soon as it is provisioned.
                await ChangeLog.AddAppliedAsync(db, op, line, sub, ChangeLog.SourceOf(op.Trigger), now, ct,
                    $"Aplicado: servicio del partner ({line.Quantity}), sin envío a Microsoft");
                return;
            }
            var (result, code) = op.Status switch
            {
                ProvisioningStatus.Accepted => (ChangeResult.Sent, (string?)ChangeLog.SentAcceptedCode),
                ProvisioningStatus.Succeeded => (ChangeResult.Sent, op.SourceConfirmedAt is null ? ChangeLog.SentNotReflectedCode : null),
                ProvisioningStatus.NeedsReconciliation => (ChangeResult.Failed, NceRules.QuantityNeedsReconciliationCode),
                _ => (ChangeResult.Failed, NceRules.QuantityApplyFailedCode),
            };
            var quantityBefore = line.Kind == OrderLineKind.NewSubscription ? 0 : _quantityBefore ?? line.PreviousQuantity;
            await ChangeLog.AddResultAsync(db, op, line, sub, quantityBefore, _statusBefore, result, code, ChangeLog.RequestIdOf(op), now, correlationId, ct);
            if (result == ChangeResult.Sent && _appliedOnReadBack)
            {
                await ChangeLog.AddAppliedAsync(db, op, line, sub, ChangeSource.ProvisioningReadBack, now, ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The log never changes the outcome of a write.
            logger.LogWarning(ex, "Could not log the result of provisioning operation {OperationId}", op.Id);
        }
        finally
        {
            _quantityBefore = null;
            _statusBefore = null;
            _appliedOnReadBack = false;
            _deliveredOutsideMicrosoft = false;
        }
    }

    // Before-state of the subscription a change is about to modify, for its change log entry.
    private int? _quantityBefore;
    private string? _statusBefore;

    // CHANGELOG-APPLIED-01: the read right after the write showed its result (the operation is settled; "Aplicado" follows "Enviado").
    private bool _appliedOnReadBack;

    // A partner service purchase: nothing goes to Microsoft.
    private bool _deliveredOutsideMicrosoft;

    /// <summary>
    /// SYNC-ONLINE-01: after a write is answered, read the affected subscription from Partner Center and, when it does not
    /// show the expected result yet (202, eventual consistency) or cannot be read, schedule the pending reconciler.
    /// </summary>
    private void ScheduleSourceCheck(ProvisioningOperation op)
    {
        op.SourceChecks = 0;
        op.SourceCheckDueAtMs = clock.GetUtcNow().Add(options.Value.OnlineSync.BackoffFor(0)).ToUnixTimeMilliseconds();
    }

    private async Task PurchaseAsync(AppDbContext db, ProvisioningOperation op, OrderLine line, Guid tenantId, string correlationId,
        DateTimeOffset? priorAttemptSince, CancellationToken ct)
    {
        var item = await db.CatalogItems.SingleAsync(i => i.Id == line.CatalogItemId, ct);
        // The partner's own services are delivered outside Microsoft: nothing to send to Partner Center.
        if (item.IsPartnerService)
        {
            // MANAGED-02: a delivered percentage plan becomes an active enrollment, with the rate frozen on its order line. It
            // is never delivered while another plan holds the service line (the unique index decides two deliveries at once).
            if (op.Mode == ProvisioningMode.Live && ManagedPlanEnrollments.IsPercentPlan(line))
            {
                var order = await db.Orders.SingleAsync(o => o.Id == line.OrderId, ct);
                if (await ManagedPlanEnrollments.ActivateAsync(db, order, line, managedServices.Value, clock.GetUtcNow(), ct) is { } taken)
                {
                    Finish(op, ProvisioningStatus.Failed, taken);
                    return;
                }
                // PLAN-TAGS-01 (a): the plan's tag in Partner Center (written when allowed, else a console task). Never fails the delivery.
                await planTags.OnPlanActivatedAsync(db, line.Id, correlationId, ct);
            }
            Finish(op, op.Mode == ProvisioningMode.DryRun ? ProvisioningStatus.DryRunCompleted : ProvisioningStatus.Succeeded, null);
            if (op.Mode == ProvisioningMode.Live)
            {
                op.SourceConfirmedAt = clock.GetUtcNow();
                _deliveredOutsideMicrosoft = true;
            }
            return;
        }
        var decision = NceRules.ValidatePurchase(item, line.Quantity);
        if (!decision.Allowed)
        {
            Finish(op, ProvisioningStatus.Failed, decision.Reason);
            return;
        }

        var cartLine = CartLineFor(item, line);
        op.RequestPayload = JsonSerializer.Serialize(cartLine, Json);

        if (op.Mode == ProvisioningMode.DryRun)
        {
            Finish(op, ProvisioningStatus.DryRunCompleted, null);
            return;
        }

        var writes = options.Value.Writes;
        if (!writes.PartnerOnRecordAttestationAccepted)
        {
            Finish(op, ProvisioningStatus.Failed, "Partner-on-record attestation has not been accepted in configuration.");
            return;
        }

        // PROV-AVAIL-01: the market the customer's availabilities are read in.
        var customerCountry = await db.Organizations.Where(o => o.Id == op.OrganizationId).Select(o => o.CountryCode).FirstOrDefaultAsync(ct);
        var country = CatalogAvailability.CountryFor(customerCountry, options.Value);
        var availabilityChecked = false;

        // PROV-AUTO-02: never buy again what Partner Center may already hold.
        var submitted = false;
        if (op.CartId is { } knownCart)
        {
            var cart = await client.GetCartAsync(tenantId, knownCart, correlationId, ct);
            if (cart is null)
            {
                Finish(op, ProvisioningStatus.NeedsReconciliation,
                    $"Cart {knownCart} no longer exists in Partner Center; check the customer's orders and reconcile before buying again.");
                return;
            }
            submitted = string.Equals(cart.Status, "Ordered", StringComparison.OrdinalIgnoreCase);
            if (!submitted && cart.ExpirationTimestamp is { } expires && expires <= clock.GetUtcNow())
            {
                // Never submitted and expired (carts last seven days): a new cart, with a new key, is the only way to buy.
                logger.LogInformation("Cart {CartId} of line {LineId} expired unsubmitted; creating a new one", knownCart, op.OrderLineId);
                op.CartId = null;
                op.IdempotencyKey = Guid.Parse(DeriveRequestId(op.RequestId, "cart"));
            }
            else if (!submitted)
            {
                // PROV-AVAIL-01: an active (never submitted) cart is not a purchase. When it references an availability that is
                // no longer the current one, or Partner Center marked its line with an error, a new cart replaces it.
                if (!await EnsureCurrentAvailabilityAsync(db, op, item, line, country, null, correlationId, ct))
                {
                    return;
                }
                availabilityChecked = true;
                cartLine = CartLineFor(item, line);
                op.RequestPayload = JsonSerializer.Serialize(cartLine, Json);
                var stale = cart.LineItems?.Any(l =>
                    l.Error is not null ||
                    (l.CatalogItemId is not null && !string.Equals(l.CatalogItemId, cartLine.CatalogItemId, StringComparison.OrdinalIgnoreCase))) == true;
                if (stale)
                {
                    RecordPartnerCenterError(op, new PartnerCenterErrorDetail(null, null, "The cart references an availability that is not current.", null,
                        PartnerCenterErrorDetail.Lines(cart)));
                    logger.LogInformation("Cart {CartId} of line {LineId} references a stale availability; creating a new one", knownCart, op.OrderLineId);
                    ReplaceCart(op, item);
                }
            }
            // An "Ordered" cart was already checked out: checkout is idempotent and answers the original order again.
        }
        else if (priorAttemptSince is { } since)
        {
            // A previous attempt left no cart ID (e.g. the process stopped before saving it): look for the order itself.
            PcOrder? existing;
            try
            {
                existing = await FindMatchingOrderAsync(tenantId, cartLine, since, null, correlationId, ct);
            }
            catch (PartnerCenterException ex)
            {
                Finish(op, ProvisioningStatus.Failed,
                    $"Could not verify in Partner Center whether this line was already bought (HTTP {ex.StatusCode}, request {ex.RequestId}); nothing was sent. Retry later.");
                return;
            }
            if (existing is not null)
            {
                op.PartnerCenterOrderId = existing.Id;
                Finish(op, ProvisioningStatus.NeedsReconciliation,
                    $"Partner Center already has order {existing.Id} for this product and quantity since the first attempt; no new purchase was sent. Verify it and reconcile.");
                return;
            }
        }

        // PROV-AVAIL-01: before a cart is created, the availability is the one Partner Center offers now.
        if (op.CartId is null && !availabilityChecked)
        {
            if (!await EnsureCurrentAvailabilityAsync(db, op, item, line, country, null, correlationId, ct))
            {
                return;
            }
            cartLine = CartLineFor(item, line);
            op.RequestPayload = JsonSerializer.Serialize(cartLine, Json);
        }

        // PROV-AVAIL-01: a 400019 (the availability was retired) refreshes it and retries once, with a new cart.
        var refreshedAfterRejection = false;
        CheckoutResult result;
        while (true)
        {
            PcCart? cartState = null;
            PartnerCenterErrorDetail? rejection = null;
            var retired = false;
            if (op.CartId is null)
            {
                // The line's idempotency key (stable across attempts) lets Partner Center recognise a repeated cart creation.
                var cartRequestId = (op.IdempotencyKey ?? op.RequestId).ToString();
                try
                {
                    cartState = await client.CreateCartAsync(tenantId, cartLine, writes.PartnerOnRecordAttestationAccepted, cartRequestId, correlationId, ct);
                    op.CartId = cartState.Id;
                    // Persist immediately: a retry must check out this cart instead of creating another purchase.
                    await db.SaveChangesAsync(ct);
                }
                catch (PartnerCenterException ex) when (ex.StatusCode is >= 400 and < 500)
                {
                    rejection = PartnerCenterErrorDetail.From(ex, null);
                    retired = CatalogAvailability.IsRetired(ex.ErrorCode, null);
                    if (!retired)
                    {
                        Fail(op, rejection, ProvisioningFailureCodes.PartnerCenterRejected);
                        return;
                    }
                }
                if (rejection is null && CatalogAvailability.IsRetired(null, cartState?.LineItems))
                {
                    // Created, but Partner Center marked the line: checking it out can only fail.
                    rejection = new PartnerCenterErrorDetail(null, null, null, null, PartnerCenterErrorDetail.Lines(cartState));
                    retired = true;
                }
            }

            if (!retired)
            {
                // Checkout is idempotent per cart, so resuming after a failure cannot buy twice.
                try
                {
                    result = await client.CheckoutCartAsync(tenantId, op.CartId!, DeriveRequestId(op.RequestId, "checkout"), correlationId, ct);
                }
                catch (PartnerCenterException ex) when (ex.StatusCode is >= 400 and < 500 && ex.StatusCode != 408 && ex.StatusCode != 429)
                {
                    // Rejected: the cart's own line errors say why (e.g. lineItems[0].error 400019). Reading it is read-only.
                    cartState = await TryGetCartAsync(tenantId, op.CartId!, correlationId, ct);
                    rejection = PartnerCenterErrorDetail.From(ex, cartState);
                    retired = CatalogAvailability.IsRetired(ex.ErrorCode, cartState?.LineItems);
                    if (!retired)
                    {
                        Fail(op, rejection, ProvisioningFailureCodes.PartnerCenterRejected);
                        return;
                    }
                    result = new CheckoutResult(null, null, null);
                }
                if (!retired && result.Error is not null)
                {
                    cartState = await TryGetCartAsync(tenantId, op.CartId!, correlationId, ct);
                    rejection = PartnerCenterErrorDetail.From(result, cartState);
                    retired = CatalogAvailability.IsRetired(null, cartState?.LineItems, result.ErrorCode);
                    if (!retired)
                    {
                        Fail(op, rejection, ProvisioningFailureCodes.PartnerCenterRejected);
                        return;
                    }
                }
                if (!retired)
                {
                    break;
                }
            }

            RecordPartnerCenterError(op, rejection!);
            if (refreshedAfterRejection)
            {
                // The refreshed availability was rejected too: no third attempt.
                Fail(op, rejection!, ProvisioningFailureCodes.AvailabilityRetired,
                    "Partner Center rejected the availability again after refreshing it once; the item's mapping must be reviewed.");
                return;
            }
            // PROV-AUTO-02: a cart that was submitted is a purchase; only an unsubmitted cart may be replaced.
            if (op.CartId is { } rejectedCart)
            {
                var current = cartState ?? await client.GetCartAsync(tenantId, rejectedCart, correlationId, ct);
                if (current is null || string.Equals(current.Status, "Ordered", StringComparison.OrdinalIgnoreCase))
                {
                    Finish(op, ProvisioningStatus.NeedsReconciliation,
                        $"Partner Center rejected cart {rejectedCart} for its availability, but the cart is {(current is null ? "gone" : "submitted")}; check the customer's orders and reconcile before buying again.");
                    return;
                }
            }
            refreshedAfterRejection = true;
            var rejectedAvailability = item.PartnerCenterAvailabilityId;
            if (!await EnsureCurrentAvailabilityAsync(db, op, item, line, country, rejectedAvailability, correlationId, ct))
            {
                return;
            }
            logger.LogInformation("Line {LineId}: availability {Old} was rejected (400019); retrying once with {New}", op.OrderLineId, rejectedAvailability, item.PartnerCenterAvailabilityId);
            cartLine = CartLineFor(item, line);
            op.RequestPayload = JsonSerializer.Serialize(cartLine, Json);
            ReplaceCart(op, item);
            await db.SaveChangesAsync(ct);
        }

        op.PartnerCenterOrderId = result.OrderId;
        op.PartnerCenterSubscriptionId = result.SubscriptionId;
        Finish(op, ProvisioningStatus.Succeeded, null);
        var recorded = await RecordPurchasedSubscriptionAsync(db, line, item, tenantId, result, correlationId, ct);
        if (recorded is null || recorded.PendingSourceSince is not null)
        {
            // Not readable yet: the reconciler confirms it with backoff (then the slower pending check and the periodic sync).
            ScheduleSourceCheck(op);
        }
        else
        {
            op.SourceConfirmedAt = clock.GetUtcNow();
            _appliedOnReadBack = true;
        }
    }

    /// <summary>
    /// SUBS-NEW-01: the purchase shows in "Mis suscripciones" right away, from the order data, instead of waiting for
    /// Microsoft to list it (up to 4 hours) and for a subscription sync. The live resource is read when Partner Center
    /// already returns it (its cancellationAllowedUntilDate is the source of truth). Never fails the purchase.
    /// </summary>
    private async Task<CustomerSubscription?> RecordPurchasedSubscriptionAsync(
        AppDbContext db, OrderLine line, CatalogItem item, Guid tenantId, CheckoutResult result, string correlationId, CancellationToken ct)
    {
        try
        {
            JsonObject? live = null;
            if (!string.IsNullOrWhiteSpace(result.SubscriptionId))
            {
                try
                {
                    live = await client.GetSubscriptionResourceAsync(tenantId, result.SubscriptionId, correlationId, ct);
                }
                catch (Exception ex) when (ex is PartnerCenterException or HttpRequestException)
                {
                    // Not readable yet while Microsoft finishes the activation: the pending worker confirms it later.
                }
            }
            var order = await db.Orders.SingleAsync(o => o.Id == line.OrderId, ct);
            return await PurchasedSubscriptions.RecordAsync(db, order, line, item, result.OrderId, result.SubscriptionId, live, clock.GetUtcNow(), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not record the purchased subscription of line {LineId}; the next sync will list it", line.Id);
            return null;
        }
    }

    private async Task ChangeSubscriptionAsync(AppDbContext db, ProvisioningOperation op, OrderLine line, Guid tenantId, string correlationId, CancellationToken ct)
    {
        var local = await db.CustomerSubscriptions.SingleAsync(s => s.Id == line.TargetSubscriptionId, ct);
        op.PartnerCenterSubscriptionId = local.PartnerCenterSubscriptionId;
        _quantityBefore = local.Quantity;
        _statusBefore = local.Status;

        // Always decide on the live resource: refundableQuantity and the cancellation window change over time.
        var resource = await client.GetSubscriptionResourceAsync(tenantId, local.PartnerCenterSubscriptionId, correlationId, ct);
        // QTY-GUARD-01: write only the subscription the line targets, as Partner Center itself identifies it.
        if (ProvisioningWriteGuard.CheckTarget(op, line, local, resource) is { } wrongTarget)
        {
            Finish(op, ProvisioningStatus.Failed, wrongTarget);
            return;
        }
        var state = NceSubscriptionState.FromResource(resource);
        var now = clock.GetUtcNow();
        // The order was approved against a base quantity. If the subscription changed since (another order, the
        // customer or Microsoft), an absolute PATCH would silently undo that change: stop and ask for a new review.
        if (line.PreviousQuantity is { } approvedBase && state.Quantity != approvedBase)
        {
            Finish(op, ProvisioningStatus.Failed,
                $"The subscription now has {state.Quantity} licenses but the order was approved from {approvedBase}. Create a new order from the current quantity.");
            return;
        }
        // SUBS-QTY-01: the portal's window (6 days by default): Partner Center's dates minus the safety margin, and for a
        // portal purchase no later than purchase + the window.
        var window = options.Value.Writes.CancellationWindow;
        var margin = CancellationWindow.Margin(window);
        var decision = op.Kind == OrderLineKind.Cancellation
            ? NceRules.ValidateCancellation(state, now, local.IsTermBased ? local.PurchasedAt?.Add(window) : null, margin)
            : NceRules.ValidateQuantityChange(state, line.Quantity, now, margin);
        if (!decision.Allowed)
        {
            Finish(op, ProvisioningStatus.Failed, decision.Reason);
            return;
        }

        if (op.Kind == OrderLineKind.Cancellation)
        {
            resource["status"] = "deleted";
        }
        else
        {
            resource["quantity"] = line.Quantity;
        }
        op.RequestPayload = Truncate(resource.ToJsonString(), 20000);
        // QTY-REJECT-01: a license change only sends a quantity of at least 1 and never a status; only an approved
        // cancellation line sends status "deleted".
        if (ProvisioningWriteGuard.CheckPatch(line, state.Status, state.Quantity, resource) is { } unsafeBody)
        {
            Finish(op, ProvisioningStatus.Failed, unsafeBody);
            return;
        }

        if (op.Mode == ProvisioningMode.DryRun)
        {
            Finish(op, ProvisioningStatus.DryRunCompleted, null);
            return;
        }

        PatchResult result;
        try
        {
            result = await client.PatchSubscriptionAsync(tenantId, local.PartnerCenterSubscriptionId, resource, op.RequestId.ToString(), correlationId, ct);
        }
        catch (PartnerCenterException ex) when (IsOutcomeUncertain(ex.StatusCode))
        {
            // A 5xx (or timeout) after the PATCH was sent does not prove it was not applied: never retry blindly.
            Finish(op, ProvisioningStatus.NeedsReconciliation,
                $"Partner Center HTTP {ex.StatusCode} (request {ex.RequestId}): the change may or may not have been applied. Reconcile before retrying.");
            return;
        }
        Finish(op, result.Accepted202 ? ProvisioningStatus.Accepted : ProvisioningStatus.Succeeded, null);
        if (!result.Accepted202)
        {
            // Applied synchronously: reflect it in "Mis suscripciones" without waiting for the next sync.
            if (op.Kind == OrderLineKind.Cancellation)
            {
                local.Status = "deleted";
            }
            else
            {
                local.Quantity = line.Quantity;
            }
        }

        // SYNC-ONLINE-01: read the subscription back right away (read-only) and save it with the operation, so "Mis
        // suscripciones" shows Partner Center's own quantity and status. A failed read never undoes the write.
        await ConfirmFromSourceAsync(db, op, line, local, tenantId, correlationId, ct);
    }

    /// <summary>
    /// Reads the subscription a change targeted and, when Partner Center shows the change, settles the operation (a 202
    /// becomes Succeeded); otherwise schedules the pending reconciler. Returns whether the change is reflected.
    /// </summary>
    internal async Task<bool> ConfirmFromSourceAsync(
        AppDbContext db, ProvisioningOperation op, OrderLine line, CustomerSubscription local, Guid tenantId, string correlationId, CancellationToken ct)
    {
        // A 200 without a confirming read keeps the optimistic values set above; a stale read must not undo them.
        var (quantity, status) = (local.Quantity, local.Status);
        var read = await sync.RefreshSubscriptionAsync(db, local, tenantId, correlationId, ct);
        var reflected = read && Reflects(op, line, local);
        if (read && !reflected && op.Status == ProvisioningStatus.Succeeded)
        {
            local.Quantity = quantity;
            local.Status = status;
        }
        if (reflected)
        {
            op.SourceConfirmedAt = clock.GetUtcNow();
            op.SourceCheckDueAtMs = null;
            if (op.Status == ProvisioningStatus.Accepted)
            {
                op.Status = ProvisioningStatus.Succeeded;
            }
            _appliedOnReadBack = true;
        }
        else if (op.SourceCheckDueAtMs is null)
        {
            ScheduleSourceCheck(op);
        }
        return reflected;
    }

    /// <summary>Whether the subscription shows the result of the change.</summary>
    internal static bool Reflects(ProvisioningOperation op, OrderLine line, CustomerSubscription sub) =>
        op.Kind == OrderLineKind.Cancellation
            ? string.Equals(sub.Status, "deleted", StringComparison.OrdinalIgnoreCase)
            : sub.Quantity == line.Quantity;

    /// <summary>Mirrors what a reconciliation read (quantity and status) onto the local row, so the log and the card agree.</summary>
    private static void MirrorState(CustomerSubscription local, NceSubscriptionState state)
    {
        local.Quantity = state.Quantity;
        if (!string.IsNullOrEmpty(state.Status))
        {
            local.Status = state.Status;
        }
    }

    /// <summary>
    /// PROV-AVAIL-01: makes <paramref name="item"/> carry the availability Partner Center offers now for its term and billing
    /// cycle (read-only lookup), updating the catalog (audited) when it changed. Returns false after finishing the operation
    /// as Failed when there is none or the lookup failed: nothing was created.
    /// </summary>
    private async Task<bool> EnsureCurrentAvailabilityAsync(
        AppDbContext db, ProvisioningOperation op, CatalogItem item, OrderLine line, string country, string? rejected, string correlationId, CancellationToken ct)
    {
        var lookup = await CatalogAvailability.LookupAsync(client, item, country, correlationId, ct, rejected);
        switch (lookup.Outcome)
        {
            case AvailabilityLookupOutcome.LookupFailed:
                logger.LogWarning("Availability lookup for item {ItemId} (line {LineId}, country {Country}) failed: {Detail}", item.Id, line.Id, country, lookup.Detail);
                Finish(op, ProvisioningStatus.Failed,
                    $"Could not read the current availability of {item.PartnerCenterProductId}:{item.PartnerCenterSkuId} in {country} ({lookup.Detail}); nothing was sent. Retry later.",
                    ProvisioningFailureCodes.AvailabilityLookupFailed);
                return false;
            case AvailabilityLookupOutcome.NoMatch:
                logger.LogWarning("No purchasable availability of {ProductId}:{SkuId} in {Country} matches {Term}/{Cycle} (line {LineId})",
                    item.PartnerCenterProductId, item.PartnerCenterSkuId, country, item.TermDuration, item.BillingCycle, line.Id);
                Finish(op, ProvisioningStatus.Failed,
                    $"Partner Center offers no purchasable availability of {item.PartnerCenterProductId}:{item.PartnerCenterSkuId} in {country} for term {item.TermDuration} and billing {item.BillingCycle}" +
                    $"{(rejected is null ? "" : $" other than {rejected}, which it rejected")}; no cart was created.",
                    rejected is null ? ProvisioningFailureCodes.AvailabilityNotFound : ProvisioningFailureCodes.AvailabilityRetired);
                return false;
            case AvailabilityLookupOutcome.Changed:
                var previous = item.PartnerCenterAvailabilityId;
                item.PartnerCenterAvailabilityId = lookup.Availability!.Id;
                await SaveCatalogItemAsync(db, item, ct);
                logger.LogInformation("Catalog item {ItemId}: availability {Old} replaced by the current {New} ({Country}, {Term}/{Cycle})",
                    item.Id, previous, item.PartnerCenterAvailabilityId, country, item.TermDuration, item.BillingCycle);
                return true;
            default:
                return true;
        }
    }

    /// <summary>Saves the catalog item's new availability (audited by the context). A concurrent edit of the item is reloaded and the availability applied on top.</summary>
    private async Task SaveCatalogItemAsync(AppDbContext db, CatalogItem item, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException ex) when (ex.Entries.All(e => e.Entity is CatalogItem))
        {
            var availability = item.PartnerCenterAvailabilityId;
            foreach (var entry in ex.Entries)
            {
                await entry.ReloadAsync(ct);
            }
            item.PartnerCenterAvailabilityId = availability;
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>A new cart for the line, with a key of its own (the old key would answer the old cart again).</summary>
    private static void ReplaceCart(ProvisioningOperation op, CatalogItem item)
    {
        op.CartId = null;
        op.IdempotencyKey = Guid.Parse(DeriveRequestId(op.RequestId, $"cart:{item.PartnerCenterAvailabilityId}"));
    }

    /// <summary>Reads a cart to learn its line errors; null when it cannot be read (never fails the caller).</summary>
    private async Task<PcCart?> TryGetCartAsync(Guid tenantId, string cartId, string correlationId, CancellationToken ct)
    {
        try
        {
            return await client.GetCartAsync(tenantId, cartId, correlationId, ct);
        }
        catch (Exception ex) when (ex is PartnerCenterException or HttpRequestException or JsonException)
        {
            logger.LogInformation("Could not read cart {CartId} for its line errors ({Error})", cartId, ex.GetType().Name);
            return null;
        }
    }

    /// <summary>PROV-AVAIL-01: keeps what Partner Center answered on the operation and logs it (codes and descriptions only).</summary>
    private void RecordPartnerCenterError(ProvisioningOperation op, PartnerCenterErrorDetail detail)
    {
        op.PartnerCenterError = detail.ToJson();
        logger.LogWarning("Partner Center rejected provisioning operation {OperationId} (line {LineId}): {Detail}", op.Id, op.OrderLineId, detail.Summary());
    }

    private void Fail(ProvisioningOperation op, PartnerCenterErrorDetail detail, string failureCode, string? lead = null)
    {
        RecordPartnerCenterError(op, detail);
        Finish(op, ProvisioningStatus.Failed, lead is null ? detail.Summary() : $"{lead} {detail.Summary()}", failureCode);
    }

    private static CartLine CartLineFor(CatalogItem item, OrderLine line) =>
        new($"{item.PartnerCenterProductId}:{item.PartnerCenterSkuId}:{item.PartnerCenterAvailabilityId}",
            line.Quantity, item.TermDuration!, item.BillingCycle!);

    /// <summary>Partner Center lists an order up to 15 minutes after it is placed: searches back that far before the first attempt.</summary>
    internal static readonly TimeSpan OrderListingLag = TimeSpan.FromMinutes(15);

    /// <summary>
    /// PROV-AUTO-02: a customer order placed since <paramref name="since"/> with this offer and quantity (preferring
    /// <paramref name="knownOrderId"/>), i.e. the purchase of this line if it already went through.
    /// </summary>
    private async Task<PcOrder?> FindMatchingOrderAsync(Guid tenantId, CartLine cartLine, DateTimeOffset since, string? knownOrderId, string correlationId, CancellationToken ct)
    {
        PcOrder? match = null;
        await foreach (var order in client.GetOrdersAsync(tenantId, correlationId, ct))
        {
            if (knownOrderId is not null && string.Equals(order.Id, knownOrderId, StringComparison.OrdinalIgnoreCase))
            {
                return order;
            }
            if (match is null && order.CreationDate is { } created && created >= since - OrderListingLag &&
                !string.Equals(order.Status, "cancelled", StringComparison.OrdinalIgnoreCase) &&
                order.LineItems?.Any(l => SameProductAndSku(l.OfferId, cartLine.CatalogItemId) && l.Quantity == cartLine.Quantity) == true)
            {
                match = order;
            }
        }
        return match;
    }

    /// <summary>
    /// PROV-AVAIL-01: an order line is this purchase when it has the same product and SKU, whatever its availability: an
    /// earlier attempt may have bought it with the availability the catalog held then.
    /// </summary>
    internal static bool SameProductAndSku(string? offerId, string catalogItemId)
    {
        static string Prefix(string id) => id.Split(':') is { Length: >= 2 } parts ? $"{parts[0]}:{parts[1]}" : id;
        return offerId is not null && string.Equals(Prefix(offerId), Prefix(catalogItemId), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Server errors and gateway timeouts leave a write's outcome unknown; 4xx means it was rejected.</summary>
    internal static bool IsOutcomeUncertain(int statusCode) => statusCode >= 500 || statusCode == 408;

    /// <summary>
    /// Resolves a subscription change whose outcome is unknown by reading the live subscription: if it already shows
    /// the approved result the operation succeeded; otherwise it failed and can be provisioned again safely.
    /// </summary>
    public async Task<ProvisioningOperation> ReconcileAsync(AppDbContext db, Guid operationId, CancellationToken ct)
    {
        var op = await db.ProvisioningOperations.SingleAsync(p => p.Id == operationId, ct);
        if (op.Status != ProvisioningStatus.NeedsReconciliation)
        {
            throw new InvalidOperationException($"Operation is {op.Status}; only operations that need reconciliation can be reconciled.");
        }
        var order = await db.Orders.Include(o => o.Lines).SingleAsync(o => o.Id == op.OrderId, ct);
        var line = order.Lines.Single(l => l.Id == op.OrderLineId);
        var org = await db.Organizations.SingleAsync(o => o.Id == order.OrganizationId, ct);
        if (op.Kind == OrderLineKind.NewSubscription)
        {
            await ReconcilePurchaseAsync(db, op, line, org.PartnerCenterTenantId!.Value, order.Id.ToString(), ct);
            await CompleteOrderIfDoneAsync(db, order, ct);
            await db.SaveChangesAsync(ct);
            return op;
        }
        var local = await db.CustomerSubscriptions.SingleAsync(s => s.Id == line.TargetSubscriptionId, ct);
        var resource = await client.GetSubscriptionResourceAsync(org.PartnerCenterTenantId!.Value, local.PartnerCenterSubscriptionId, order.Id.ToString(), ct);
        var state = NceSubscriptionState.FromResource(resource);

        var applied = op.Kind == OrderLineKind.Cancellation
            ? string.Equals(state.Status, "deleted", StringComparison.OrdinalIgnoreCase)
            : state.Quantity == line.Quantity;
        Finish(op, applied ? ProvisioningStatus.Succeeded : ProvisioningStatus.Failed,
            applied ? null : $"Reconciled: the change was not applied (live quantity {state.Quantity}, status {state.Status}). It can be provisioned again.");
        if (applied && op.Mode == ProvisioningMode.Live)
        {
            // CHANGELOG-APPLIED-01: the partner's reconciliation read Microsoft and found the change applied.
            MirrorState(local, state);
            await ChangeLog.ConfirmAppliedAsync(db, op, line, local, ChangeSource.AdminConsole, clock.GetUtcNow(), ct);
        }
        await CompleteOrderIfDoneAsync(db, order, ct);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Reconciled provisioning operation {OperationId}: applied={Applied}", op.Id, applied);
        return op;
    }

    /// <summary>
    /// PROV-AUTO-02: settles a purchase whose outcome was unknown. If Partner Center holds the order (the recorded cart was
    /// submitted, or a matching order exists since the first attempt) the line is done; otherwise it can be bought again.
    /// </summary>
    private async Task ReconcilePurchaseAsync(AppDbContext db, ProvisioningOperation op, OrderLine line, Guid tenantId, string correlationId, CancellationToken ct)
    {
        var item = await db.CatalogItems.SingleAsync(i => i.Id == line.CatalogItemId, ct);
        var starts = await db.ProvisioningOperations.AsNoTracking()
            .Where(p => p.OrderLineId == op.OrderLineId && p.Mode == ProvisioningMode.Live && p.StartedAt != null)
            .Select(p => p.StartedAt).ToListAsync(ct);
        var since = starts.Min() ?? op.CreatedAt;
        var found = await FindMatchingOrderAsync(tenantId, CartLineFor(item, line), since, op.PartnerCenterOrderId, correlationId, ct);
        if (found is null && op.CartId is { } cartId &&
            string.Equals((await client.GetCartAsync(tenantId, cartId, correlationId, ct))?.Status, "Ordered", StringComparison.OrdinalIgnoreCase))
        {
            // Submitted but not listed yet: checkout is idempotent and answers the original order.
            var result = await client.CheckoutCartAsync(tenantId, cartId, DeriveRequestId(op.RequestId, "checkout"), correlationId, ct);
            found = result.OrderId is null ? null : new PcOrder(result.OrderId, null, null,
                result.SubscriptionId is null ? null : [new PcOrderLineItem(0, null, result.SubscriptionId, line.Quantity)]);
        }
        if (found is null)
        {
            Finish(op, ProvisioningStatus.Failed, "Reconciled: Partner Center has no order for this line. It can be provisioned again.");
            return;
        }
        op.PartnerCenterOrderId = found.Id;
        op.PartnerCenterSubscriptionId ??= found.LineItems?.FirstOrDefault(l => l.SubscriptionId is not null)?.SubscriptionId;
        Finish(op, ProvisioningStatus.Succeeded, null);
        logger.LogInformation("Reconciled purchase {OperationId}: Partner Center order {PcOrderId}", op.Id, found.Id);
    }

    private static async Task CompleteOrderIfDoneAsync(AppDbContext db, Order order, CancellationToken ct)
    {
        if (order.Status is not (OrderStatus.Provisioning or OrderStatus.ProvisioningFailed))
        {
            return;
        }
        var live = await db.ProvisioningOperations.Where(p => p.OrderId == order.Id && p.Mode == ProvisioningMode.Live).ToListAsync(ct);
        // Lines whose latest live operation succeeded (or was accepted for async completion) count as done.
        var done = order.Lines.Where(l => !l.IsDeleted).All(l => live
            .Where(p => p.OrderLineId == l.Id).OrderByDescending(p => p.CreatedAt).FirstOrDefault()?.Status
                is ProvisioningStatus.Succeeded or ProvisioningStatus.Accepted);
        if (order.Status == OrderStatus.Provisioning)
        {
            order.CompleteProvisioning(done);
        }
        else if (done)
        {
            order.Status = OrderStatus.Provisioned;
        }
    }

    private void Finish(ProvisioningOperation op, ProvisioningStatus status, string? error, string? failureCode = null)
    {
        op.Status = status;
        op.Error = error is null ? null : Truncate(error);
        op.FailureCode = status == ProvisioningStatus.Failed ? failureCode : null;
        op.CompletedAt = status is ProvisioningStatus.Pending or ProvisioningStatus.InProgress ? null : clock.GetUtcNow();
    }

    /// <summary>A second stable ID derived from the operation, for the checkout call that follows cart creation.</summary>
    internal static string DeriveRequestId(Guid requestId, string purpose) =>
        new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"{requestId:N}:{purpose}")).AsSpan(0, 16)).ToString();

    private static string Truncate(string value, int max = 2000) => value.Length > max ? value[..max] : value;
}

/// <summary>Another runner claimed the operation first (PROV-AUTO-02): this run stops without sending anything.</summary>
public sealed class ProvisioningClaimLostException(Guid operationId)
    : Exception($"Provisioning operation {operationId} was claimed by another runner.");
