using CspCommerce.Api.Domain;
using CspCommerce.Api.PartnerCenter;
using CspCommerce.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Provisioning;

/// <summary>What self-service direct execution decided for an order (SYNC-ONLINE-01).</summary>
/// <param name="Execute">Approve it with the customer's confirmation and send it to Partner Center now.</param>
/// <param name="HoldCode">Why it waits for the partner's review instead (a live-write safeguard); null when not applicable.</param>
public sealed record SelfServiceDecision(bool Execute, string? HoldCode)
{
    public static readonly SelfServiceDecision NotApplicable = new(false, null);
}

/// <summary>
/// SYNC-ONLINE-01, PartnerCenter:Writes:SelfServiceDirectExecution: an order the customer confirmed in the self-service
/// portal (a customer admin's submission, or a customer admin's approval of a user's request) is approved by that
/// confirmation and queued for Partner Center at once, instead of waiting for the partner's review. Nothing else is
/// relaxed: the window, minimum, pending-change and purchase-terms rules ran when the order was built and submitted;
/// here the live-write safeguards (<see cref="ProvisioningGate.CheckLiveAsync"/>: Live mode, Partner Center enabled, linked
/// tenant on the effective allowlist, which PROV-AUTO-03 extends to customers with an active self-service portal, attestation) and PROV-AUTO-02's order age apply, and provisioning itself keeps idempotency
/// keys, the per-line unique active operation, the live re-validation of the subscription and NeedsReconciliation.
/// When a safeguard blocks, the order stays pending the partner's review with the safeguard's code.
/// </summary>
public static class SelfServiceExecution
{
    public static async Task<SelfServiceDecision> DecideAsync(
        AppDbContext db, PartnerCenterOptions options, IPartnerCenterWriteAllowlist allowlist, Order order, DateTimeOffset now, CancellationToken ct)
    {
        if (!options.Writes.SelfServiceDirectExecution)
        {
            return SelfServiceDecision.NotApplicable;
        }
        var tenantId = await db.Organizations.Where(o => o.Id == order.OrganizationId).Select(o => o.PartnerCenterTenantId).FirstOrDefaultAsync(ct);
        if (await ProvisioningGate.CheckLiveAsync(options, tenantId, allowlist, ct) is { } blocked)
        {
            return new SelfServiceDecision(false, blocked);
        }
        if (!await CancellationsWithinThresholdAsync(db, options.Writes, order, ct))
        {
            // PROV-AUTO-03: cancelling deletes the subscription in Microsoft; above the threshold it waits for the partner's approval.
            return new SelfServiceDecision(false, ProvisioningErrorCodes.CancellationNeedsPartnerApproval);
        }
        if (order.SubmittedAt is { } placed && now - placed > TimeSpan.FromHours(options.Writes.AutoProvisionMaxOrderAgeHours))
        {
            // A request a customer admin approves days later is reviewed by the partner, as PROV-AUTO-02 does for approvals.
            return new SelfServiceDecision(false, ProvisioningErrorCodes.AutoOrderTooOld);
        }
        return new SelfServiceDecision(true, null);
    }

    /// <summary>
    /// PROV-AUTO-03: whether every cancellation line of <paramref name="order"/> may be executed by the customer's own
    /// confirmation: each target subscription (counted on its own, never summed) has at most
    /// <see cref="PartnerCenterWriteOptions.SelfServiceDirectCancellationMaxQuantity"/> licenses, taking the larger of the
    /// quantity recorded on the line and the subscription's current one. True when the order cancels nothing; false when the
    /// threshold is 0 or a target cannot be found (fail closed).
    /// </summary>
    public static async Task<bool> CancellationsWithinThresholdAsync(AppDbContext db, PartnerCenterWriteOptions writes, Order order, CancellationToken ct)
    {
        var cancellations = order.Lines.Where(l => !l.IsDeleted && l.Kind == OrderLineKind.Cancellation).ToList();
        if (cancellations.Count == 0)
        {
            return true;
        }
        var max = writes.SelfServiceDirectCancellationMaxQuantity;
        if (max <= 0 || cancellations.Any(l => l.TargetSubscriptionId is null))
        {
            return false;
        }
        var ids = cancellations.Select(l => l.TargetSubscriptionId!.Value).Distinct().ToList();
        var quantities = await db.CustomerSubscriptions.AsNoTracking().Where(s => ids.Contains(s.Id))
            .Select(s => new { s.Id, s.Quantity }).ToDictionaryAsync(s => s.Id, s => s.Quantity, ct);
        return cancellations.All(l => quantities.TryGetValue(l.TargetSubscriptionId!.Value, out var current) &&
                                      Math.Max(current, l.PreviousQuantity ?? 0) <= max);
    }

    /// <summary>
    /// Applies the decision to an order that just reached the partner's review (call inside the transition, before saving).
    /// Returns true when operations were staged and the order must be queued once the save succeeds.
    /// </summary>
    public static bool Apply(
        AppDbContext db, Order order, SelfServiceDecision decision, IReadOnlyCollection<ProvisioningOperation> existing, Guid requestedBy,
        Guid instanceId, DateTimeOffset now)
    {
        if (order.Status != OrderStatus.PendingPartnerReview)
        {
            return false;
        }
        if (!decision.Execute)
        {
            order.SelfServiceHoldCode = decision.HoldCode;
            return false;
        }
        order.ApproveBySelfService(now);
        if (ProvisioningGate.Stage(db, order, existing, ProvisioningMode.Live, requestedBy, instanceId, ProvisioningTrigger.SelfService).Added > 0)
        {
            order.StartProvisioning();
            return true;
        }
        return false;
    }
}
