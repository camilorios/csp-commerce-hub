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
/// here the live-write safeguards (<see cref="ProvisioningGate.CheckLive"/>: Live mode, Partner Center enabled, linked
/// and allowlisted tenant, attestation) and PROV-AUTO-02's order age apply, and provisioning itself keeps idempotency
/// keys, the per-line unique active operation, the live re-validation of the subscription and NeedsReconciliation.
/// When a safeguard blocks, the order stays pending the partner's review with the safeguard's code.
/// </summary>
public static class SelfServiceExecution
{
    public static async Task<SelfServiceDecision> DecideAsync(AppDbContext db, PartnerCenterOptions options, Order order, DateTimeOffset now, CancellationToken ct)
    {
        if (!options.Writes.SelfServiceDirectExecution)
        {
            return SelfServiceDecision.NotApplicable;
        }
        var tenantId = await db.Organizations.Where(o => o.Id == order.OrganizationId).Select(o => o.PartnerCenterTenantId).FirstOrDefaultAsync(ct);
        if (ProvisioningGate.CheckLive(options, tenantId) is { } blocked)
        {
            return new SelfServiceDecision(false, blocked);
        }
        if (!options.Writes.SelfServiceDirectCancellation && order.Lines.Any(l => !l.IsDeleted && l.Kind == OrderLineKind.Cancellation))
        {
            // QTY-REJECT-01: cancelling deletes the subscription in Microsoft; it always waits for the partner's explicit approval.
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
