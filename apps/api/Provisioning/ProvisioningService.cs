using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CspCommerce.Api.Domain;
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
    ILogger<ProvisioningService> logger)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task RunAsync(AppDbContext db, Guid orderId, ProvisioningMode mode, CancellationToken ct)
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

        op.Status = ProvisioningStatus.InProgress;
        op.Attempts++;
        op.StartedAt ??= clock.GetUtcNow();
        await db.SaveChangesAsync(ct);

        try
        {
            switch (op.Kind)
            {
                case OrderLineKind.NewSubscription:
                    await PurchaseAsync(db, op, line, tenantId, correlationId, ct);
                    break;
                case OrderLineKind.QuantityChange:
                case OrderLineKind.Cancellation:
                    await ChangeSubscriptionAsync(db, op, line, tenantId, correlationId, ct);
                    break;
            }
        }
        catch (PartnerCenterException ex)
        {
            Finish(op, ProvisioningStatus.Failed, $"Partner Center HTTP {ex.StatusCode}{(ex.ErrorCode is { } c ? $" code {c}" : "")} (request {ex.RequestId})");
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

        await db.SaveChangesAsync(ct);
        logger.LogInformation("Provisioning {Kind} ({Mode}) for line {LineId} finished with {Status}", op.Kind, op.Mode, op.OrderLineId, op.Status);
    }

    private async Task PurchaseAsync(AppDbContext db, ProvisioningOperation op, OrderLine line, Guid tenantId, string correlationId, CancellationToken ct)
    {
        var item = await db.CatalogItems.SingleAsync(i => i.Id == line.CatalogItemId, ct);
        // The partner's own services are delivered outside Microsoft: nothing to send to Partner Center.
        if (item.IsPartnerService)
        {
            Finish(op, op.Mode == ProvisioningMode.DryRun ? ProvisioningStatus.DryRunCompleted : ProvisioningStatus.Succeeded, null);
            return;
        }
        var decision = NceRules.ValidatePurchase(item, line.Quantity);
        if (!decision.Allowed)
        {
            Finish(op, ProvisioningStatus.Failed, decision.Reason);
            return;
        }

        var cartLine = new CartLine(
            $"{item.PartnerCenterProductId}:{item.PartnerCenterSkuId}:{item.PartnerCenterAvailabilityId}",
            line.Quantity, item.TermDuration!, item.BillingCycle!);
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

        if (op.CartId is null)
        {
            op.CartId = await client.CreateCartAsync(tenantId, cartLine, writes.PartnerOnRecordAttestationAccepted, op.RequestId.ToString(), correlationId, ct);
            // Persist immediately: a retry must check out this cart instead of creating another purchase.
            await db.SaveChangesAsync(ct);
        }

        // Checkout is idempotent per cart, so resuming after a failure cannot buy twice.
        var result = await client.CheckoutCartAsync(tenantId, op.CartId, DeriveRequestId(op.RequestId, "checkout"), correlationId, ct);
        if (result.Error is not null)
        {
            Finish(op, ProvisioningStatus.Failed, Truncate(result.Error));
            return;
        }
        op.PartnerCenterOrderId = result.OrderId;
        op.PartnerCenterSubscriptionId = result.SubscriptionId;
        Finish(op, ProvisioningStatus.Succeeded, null);
    }

    private async Task ChangeSubscriptionAsync(AppDbContext db, ProvisioningOperation op, OrderLine line, Guid tenantId, string correlationId, CancellationToken ct)
    {
        var local = await db.CustomerSubscriptions.SingleAsync(s => s.Id == line.TargetSubscriptionId, ct);
        op.PartnerCenterSubscriptionId = local.PartnerCenterSubscriptionId;

        // Always decide on the live resource: refundableQuantity and the cancellation window change over time.
        var resource = await client.GetSubscriptionResourceAsync(tenantId, local.PartnerCenterSubscriptionId, correlationId, ct);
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
        var decision = op.Kind == OrderLineKind.Cancellation
            ? NceRules.ValidateCancellation(state, now)
            : NceRules.ValidateQuantityChange(state, line.Quantity, now);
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
        var local = await db.CustomerSubscriptions.SingleAsync(s => s.Id == line.TargetSubscriptionId, ct);
        var resource = await client.GetSubscriptionResourceAsync(org.PartnerCenterTenantId!.Value, local.PartnerCenterSubscriptionId, order.Id.ToString(), ct);
        var state = NceSubscriptionState.FromResource(resource);

        var applied = op.Kind == OrderLineKind.Cancellation
            ? string.Equals(state.Status, "deleted", StringComparison.OrdinalIgnoreCase)
            : state.Quantity == line.Quantity;
        Finish(op, applied ? ProvisioningStatus.Succeeded : ProvisioningStatus.Failed,
            applied ? null : $"Reconciled: the change was not applied (live quantity {state.Quantity}, status {state.Status}). It can be provisioned again.");
        await CompleteOrderIfDoneAsync(db, order, ct);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Reconciled provisioning operation {OperationId}: applied={Applied}", op.Id, applied);
        return op;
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

    private void Finish(ProvisioningOperation op, ProvisioningStatus status, string? error)
    {
        op.Status = status;
        op.Error = error is null ? null : Truncate(error);
        op.CompletedAt = status is ProvisioningStatus.Pending or ProvisioningStatus.InProgress ? null : clock.GetUtcNow();
    }

    /// <summary>A second stable ID derived from the operation, for the checkout call that follows cart creation.</summary>
    internal static string DeriveRequestId(Guid requestId, string purpose) =>
        new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"{requestId:N}:{purpose}")).AsSpan(0, 16)).ToString();

    private static string Truncate(string value, int max = 2000) => value.Length > max ? value[..max] : value;
}
