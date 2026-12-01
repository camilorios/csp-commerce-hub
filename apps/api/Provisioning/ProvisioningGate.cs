using CspCommerce.Api.Domain;
using CspCommerce.Api.PartnerCenter;
using CspCommerce.Api.Persistence;

namespace CspCommerce.Api.Provisioning;

/// <summary>
/// Stable codes (ProblemDetails extension <c>code</c>) that say why provisioning cannot run. The portal maps each one to a
/// clear message in Spanish (PROV-AUTO-01) instead of the generic "unexpected error".
/// </summary>
public static class ProvisioningErrorCodes
{
    /// <summary>PartnerCenter:Writes:Mode is Disabled: nothing at all is sent (not even a dry run).</summary>
    public const string WriteDisabled = "provisioning-write-disabled";

    /// <summary>PartnerCenter:Writes:Mode is DryRun: payloads are validated and recorded, never sent.</summary>
    public const string WriteDryRun = "provisioning-write-dry-run";

    /// <summary>PartnerCenter:Enabled is false: there is no Partner Center connection to send through.</summary>
    public const string PartnerCenterDisabled = "provisioning-partner-center-disabled";

    /// <summary>The customer organization has no Partner Center tenant.</summary>
    public const string TenantNotLinked = "provisioning-tenant-not-linked";

    /// <summary>
    /// The customer tenant is not on the effective write allowlist: not in PartnerCenter:Writes:TenantAllowlist and (with
    /// PartnerCenter:Writes:AllowActiveSelfServicePortals) without an active self-service portal (PROV-AUTO-03).
    /// </summary>
    public const string TenantNotAllowed = "provisioning-tenant-not-allowed";

    /// <summary>PartnerCenter:Writes:PartnerOnRecordAttestationAccepted is false.</summary>
    public const string AttestationMissing = "provisioning-attestation-missing";

    /// <summary>Live writes are allowed but PartnerCenter:Writes:AutoProvision is false: a platform admin starts it by hand.</summary>
    public const string AutoProvisionOff = "provisioning-auto-off";

    /// <summary>Partner Center rejected or failed the write (see the operation detail).</summary>
    public const string PartnerCenterError = "provisioning-partner-center-error";

    /// <summary>Provisioning is already running for the order.</summary>
    public const string AlreadyRunning = "provisioning-already-running";

    /// <summary>Every line already succeeded or needs reconciliation first.</summary>
    public const string NothingToProvision = "provisioning-nothing-to-do";

    /// <summary>The order is not in a state that can be provisioned.</summary>
    public const string InvalidOrderStatus = "provisioning-invalid-order-status";

    /// <summary>
    /// PROV-AUTO-02: the order was submitted more than PartnerCenter:Writes:AutoProvisionMaxOrderAgeHours before the
    /// partner's approval, so it is not provisioned automatically; a platform admin decides by hand.
    /// </summary>
    public const string AutoOrderTooOld = "provisioning-auto-order-too-old";

    /// <summary>QTY-REJECT-01: a cancellation is never executed by the customer's own confirmation; the partner approves it.</summary>
    public const string CancellationNeedsPartnerApproval = "provisioning-cancellation-needs-partner-approval";

    /// <summary>PROV-AUTO-02: the order was submitted before AutoProvision was turned on: activating the flag never sweeps the backlog.</summary>
    public const string AutoOrderPredatesActivation = "provisioning-auto-order-predates-activation";
}

/// <summary>Whether provisioning of an order would be automatic, and if not, why (shown on the order timeline).</summary>
public sealed record ProvisioningReadinessDto(
    PartnerCenterWriteMode WriteMode, bool AutoProvision, bool LiveAllowed, bool Automatic, string? BlockedCode);

/// <summary>
/// The safeguards every live write goes through, shared by manual provisioning and automatic provisioning on partner
/// approval: write mode Live, Partner Center enabled, customer tenant linked and on the effective allowlist (PROV-AUTO-03),
/// partner attestation.
/// </summary>
public static class ProvisioningGate
{
    /// <summary>
    /// Null when a live write to <paramref name="tenantId"/> is allowed; otherwise the blocking code. The tenant must be on
    /// the effective allowlist (PROV-AUTO-03: PartnerCenter:Writes:TenantAllowlist, plus customers with an active
    /// self-service portal when PartnerCenter:Writes:AllowActiveSelfServicePortals is on), asked only once the cheaper
    /// configuration checks passed.
    /// </summary>
    public static async Task<string?> CheckLiveAsync(
        PartnerCenterOptions options, Guid? tenantId, IPartnerCenterWriteAllowlist allowlist, CancellationToken ct)
    {
        var writes = options.Writes;
        if (writes.Mode == PartnerCenterWriteMode.Disabled)
        {
            return ProvisioningErrorCodes.WriteDisabled;
        }
        if (writes.Mode != PartnerCenterWriteMode.Live)
        {
            return ProvisioningErrorCodes.WriteDryRun;
        }
        if (!options.Enabled)
        {
            return ProvisioningErrorCodes.PartnerCenterDisabled;
        }
        if (tenantId is not { } tenant)
        {
            return ProvisioningErrorCodes.TenantNotLinked;
        }
        if (!await allowlist.IsAllowedAsync(tenant, ct))
        {
            return ProvisioningErrorCodes.TenantNotAllowed;
        }
        if (!writes.PartnerOnRecordAttestationAccepted)
        {
            return ProvisioningErrorCodes.AttestationMissing;
        }
        return null;
    }

    /// <param name="liveBlocked">What <see cref="CheckLiveAsync"/> answered for the order's customer.</param>
    /// <param name="autoBlocked">Why this particular order is not automatic even with the flag on (PROV-AUTO-02), if so.</param>
    public static ProvisioningReadinessDto Readiness(PartnerCenterOptions options, string? liveBlocked, string? autoBlocked = null)
    {
        var automatic = liveBlocked is null && options.Writes.AutoProvision && autoBlocked is null;
        return new ProvisioningReadinessDto(options.Writes.Mode, options.Writes.AutoProvision, liveBlocked is null, automatic,
            liveBlocked ?? (automatic ? null : options.Writes.AutoProvision ? autoBlocked : ProvisioningErrorCodes.AutoProvisionOff));
    }

    /// <summary>When an order counts as placed for the automatic-provisioning window: its submission (or creation).</summary>
    public static DateTimeOffset PlacedAt(Order order) => order.SubmittedAt ?? order.CreatedAt;

    /// <summary>
    /// PROV-AUTO-02: null when the partner's approval at <paramref name="approvedAt"/> may provision the order
    /// automatically; otherwise the code of the rule that keeps it for a person. Manual provisioning is not affected.
    /// </summary>
    public static string? CheckAutoEligibility(Order order, PartnerCenterWriteOptions writes, DateTimeOffset activatedAt, DateTimeOffset approvedAt)
    {
        var placedAt = PlacedAt(order);
        if (placedAt < activatedAt)
        {
            return ProvisioningErrorCodes.AutoOrderPredatesActivation;
        }
        if (approvedAt - placedAt > TimeSpan.FromHours(writes.AutoProvisionMaxOrderAgeHours))
        {
            return ProvisioningErrorCodes.AutoOrderTooOld;
        }
        return null;
    }

    /// <summary>
    /// Idempotency key of an order line's purchase (PROV-AUTO-02): derived from the line only, so every attempt to buy
    /// that line, whoever starts it and however often, creates its cart with the same MS-RequestId.
    /// </summary>
    public static Guid LineIdempotencyKey(Guid orderLineId) =>
        new(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{orderLineId:N}:purchase")).AsSpan(0, 16));

    /// <summary>
    /// Adds the operations an order still needs, resuming interrupted ones instead of duplicating them and never
    /// repeating a live change that succeeded or awaits reconciliation. A retried purchase keeps the cart it already
    /// created, so checkout (idempotent per cart) cannot buy twice. Returns how many were added and resumed.
    /// </summary>
    public static (int Added, int Resumed) Stage(
        AppDbContext db, Order order, IReadOnlyCollection<ProvisioningOperation> existing, ProvisioningMode mode, Guid requestedBy, Guid instanceId,
        ProvisioningTrigger trigger = ProvisioningTrigger.Manual)
    {
        var added = 0;
        var resumed = 0;
        foreach (var line in order.Lines.Where(l => !l.IsDeleted))
        {
            var latest = existing.Where(p => p.OrderLineId == line.Id).OrderByDescending(p => p.CreatedAt).FirstOrDefault();
            // Interrupted operations (pending, or stuck in progress after a restart) are resumed, not duplicated.
            if (latest?.Status is ProvisioningStatus.Pending or ProvisioningStatus.InProgress)
            {
                // This instance's queue takes the work over.
                latest.OwnerInstanceId = instanceId;
                resumed++;
                continue;
            }
            // Never repeat a live change that succeeded or whose outcome must be reconciled first.
            if (mode == ProvisioningMode.Live && latest?.Status is ProvisioningStatus.Succeeded or ProvisioningStatus.Accepted or ProvisioningStatus.NeedsReconciliation)
            {
                continue;
            }
            db.ProvisioningOperations.Add(new ProvisioningOperation
            {
                OrderId = order.Id,
                OrderLineId = line.Id,
                OrganizationId = order.OrganizationId,
                Kind = line.Kind,
                Mode = mode,
                RequestedBy = requestedBy,
                // A retried purchase checks out the cart it already created (idempotent) instead of buying again.
                CartId = mode == ProvisioningMode.Live ? latest?.CartId : null,
                // ...and when no cart was recorded, creates it with the line's key, so a lost response is not a second cart.
                IdempotencyKey = mode == ProvisioningMode.Live && line.Kind == OrderLineKind.NewSubscription
                    ? latest?.IdempotencyKey ?? LineIdempotencyKey(line.Id)
                    : null,
                OwnerInstanceId = instanceId,
                Trigger = trigger,
            });
            added++;
        }
        return (added, resumed);
    }
}
