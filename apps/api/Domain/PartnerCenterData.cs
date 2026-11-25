namespace CspCommerce.Api.Domain;

/// <summary>Read-only mirror of a Partner Center subscription. Partner Center is the source of truth.</summary>
public class CustomerSubscription : Entity
{
    public Guid OrganizationId { get; set; }
    public Organization? Organization { get; set; }

    /// <summary>Partner Center subscription ID (unique).</summary>
    public required string PartnerCenterSubscriptionId { get; set; }

    public string? OfferId { get; set; }
    public string? OfferName { get; set; }
    public string? FriendlyName { get; set; }
    public string? ProductType { get; set; }
    public int Quantity { get; set; }
    public string? UnitType { get; set; }
    public string? Status { get; set; }
    public string? BillingCycle { get; set; }
    public string? TermDuration { get; set; }
    public bool AutoRenewEnabled { get; set; }
    public bool IsTrial { get; set; }
    public DateTimeOffset? EffectiveStartDate { get; set; }
    public DateTimeOffset? CommitmentEndDate { get; set; }
    public DateTimeOffset? CancellationAllowedUntilDate { get; set; }

    public DateTimeOffset LastSyncedAt { get; set; }

    /// <summary>Set when a sync no longer finds the subscription in Partner Center; cleared if it reappears.</summary>
    public DateTimeOffset? MissingFromSourceSince { get; set; }

    /// <summary>
    /// Bought through the portal (SUBS-NEW-01): the order and line it came from, and when Partner Center confirmed the
    /// purchase. Null for subscriptions that were only ever mirrored from Partner Center.
    /// </summary>
    public Guid? SourceOrderId { get; set; }

    public Guid? SourceOrderLineId { get; set; }

    /// <summary>Partner Center order of the purchase; matches the subscription's <c>orderId</c> when it is listed.</summary>
    public string? PartnerCenterOrderId { get; set; }

    public DateTimeOffset? PurchasedAt { get; set; }

    /// <summary>
    /// Set when the subscription was recorded from the order data right after a successful purchase and Partner Center
    /// has not listed it yet (Microsoft can take up to 4 hours); cleared when a sync or a read finds it.
    /// </summary>
    public DateTimeOffset? PendingSourceSince { get; set; }

    /// <summary>Prefix of <see cref="PartnerCenterSubscriptionId"/> while Partner Center has not returned the real ID yet.</summary>
    public const string PlaceholderIdPrefix = "pending:";

    /// <summary>Partner Center did not return a subscription ID yet: it cannot be read or changed until it is listed.</summary>
    public bool HasPlaceholderId => PartnerCenterSubscriptionId.StartsWith(PlaceholderIdPrefix, StringComparison.Ordinal);

    /// <summary>Microsoft's NCE cancellation window: 7 calendar days (168 hours) after a purchase, renewal or addition.</summary>
    public static readonly TimeSpan NceCancellationWindow = TimeSpan.FromHours(CancellationWindow.MicrosoftHours);

    /// <summary>
    /// Term subscriptions (licenses) have a cancellation window; consumption offers such as Azure plan have no term.
    /// </summary>
    public bool IsTermBased => !string.IsNullOrWhiteSpace(TermDuration) &&
        !string.Equals(ProductType, "Azure", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// SUBS-QTY-01: until when the portal lets this subscription be cancelled or reduced (see
    /// <see cref="CancellationWindow.Deadline"/>): the earlier of Partner Center's <c>cancellationAllowedUntilDate</c> minus
    /// the safety margin and, for a term purchase made through the portal, the purchase time plus the portal window
    /// (<paramref name="portalWindow"/>, 144 hours by default). Null for offers without a term (Azure plan) or when nothing is known.
    /// </summary>
    public DateTimeOffset? CancelAllowedUntil(TimeSpan portalWindow) =>
        CancellationWindow.Deadline(CancellationAllowedUntilDate, PurchasedAt, IsTermBased, portalWindow);
}

/// <summary>
/// SUBS-QTY-01: the portal's own deadline to cancel or reduce a term subscription. Microsoft allows 7 days (168 h); the
/// portal closes earlier (PartnerCenter:Writes:CancellationWindowHours, 144 h = 6 days by default) so a request approved
/// on the last day still reaches Partner Center before Microsoft's window closes.
/// Rule: deadline = min(Partner Center's cancellationAllowedUntilDate − margin, purchase + portal window), where
/// margin = 168 h − portal window; either term alone when the other is unknown.
/// </summary>
public static class CancellationWindow
{
    public const int MicrosoftHours = 168;

    public const int DefaultPortalHours = 144;

    public static readonly TimeSpan DefaultPortal = TimeSpan.FromHours(DefaultPortalHours);

    /// <summary>How much earlier than Microsoft the portal closes: 168 h minus the portal window (24 h by default), never negative.</summary>
    public static TimeSpan Margin(TimeSpan portalWindow)
    {
        var margin = TimeSpan.FromHours(MicrosoftHours) - portalWindow;
        return margin > TimeSpan.Zero ? margin : TimeSpan.Zero;
    }

    /// <param name="partnerCenterUntil">Partner Center's <c>cancellationAllowedUntilDate</c> (Microsoft's own deadline).</param>
    /// <param name="purchasedAt">When the portal bought it; null for subscriptions only mirrored from Partner Center.</param>
    /// <param name="isTermBased">Only term subscriptions get the purchase-based deadline.</param>
    public static DateTimeOffset? Deadline(DateTimeOffset? partnerCenterUntil, DateTimeOffset? purchasedAt, bool isTermBased, TimeSpan portalWindow)
    {
        var own = isTermBased ? purchasedAt?.Add(portalWindow) : null;
        var fromPartnerCenter = partnerCenterUntil?.Subtract(Margin(portalWindow));
        if (fromPartnerCenter is not { } pc)
        {
            return own;
        }
        return own is { } o && o < pc ? o : pc;
    }
}

/// <summary>
/// Partner Center catalog entry as discovered. Kept separate from the internal marketplace catalog (Sprint 3),
/// which references these IDs but owns its own pricing and visibility.
/// </summary>
public class PartnerCenterProduct : Entity
{
    public required string ProductId { get; set; }
    public required string Country { get; set; }
    public required string TargetView { get; set; }
    public string? Title { get; set; }
    public string? Description { get; set; }
    public string? ProductType { get; set; }
    public string? PublisherName { get; set; }
    public DateTimeOffset LastSyncedAt { get; set; }
}

public enum SyncKind
{
    Customers,
    Subscriptions,
    Products,

    /// <summary>CATALOG-SYNC-01: the marketplace catalog items from Partner Center's products, SKUs and availabilities.</summary>
    Catalog,
}

public enum SyncStatus
{
    Pending,
    Running,
    Succeeded,
    CompletedWithErrors,
    Failed,
}

/// <summary>SYNC-ONLINE-01: who started a sync run.</summary>
public enum SyncTrigger
{
    /// <summary>A partner manager pressed "Sincronizar" in the console.</summary>
    Manual,

    /// <summary>The periodic online sync (PartnerCenter:OnlineSync).</summary>
    Scheduled,

    /// <summary>A customer pressed "Actualizar" in "Mis suscripciones" (only their organization).</summary>
    Customer,

    /// <summary>
    /// ACCESS-AUTO-03: the first sign-in of a customer tenant that Partner Center knew but the portal did not yet created
    /// its organization; this first sync reads only that organization's subscriptions.
    /// </summary>
    FirstSignIn,
}

public class SyncRun : Entity
{
    /// <summary><see cref="Scope"/> of a run over every customer (as opposed to one organization).</summary>
    public const string AllScope = "all";

    public SyncKind Kind { get; set; }

    public SyncTrigger Trigger { get; set; } = SyncTrigger.Manual;

    /// <summary>
    /// "all", or the organization ID of a customer-requested run. A unique partial index allows one active (pending or
    /// running) run per kind and scope, across every API instance.
    /// </summary>
    public string Scope { get; set; } = AllScope;

    /// <summary>Organization of a customer-requested run; null for runs over every customer.</summary>
    public Guid? OrganizationId { get; set; }

    /// <summary>Unique per scheduled slot ("Subscriptions@29384000"): one scheduled run per slot across replicas.</summary>
    public string? ScheduleKey { get; set; }

    public SyncStatus Status { get; set; }
    public Guid? RequestedBy { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public int ItemsRead { get; set; }
    public int ItemsCreated { get; set; }
    public int ItemsUpdated { get; set; }
    public int ItemsFailed { get; set; }

    /// <summary>CATALOG-SYNC-01: catalog items this run marked as no longer offered by Partner Center.</summary>
    public int ItemsRetired { get; set; }

    /// <summary>
    /// CATALOG-SYNC-02: new Partner Center offers this run did not create as drafts because their term and billing cycle are
    /// not in PartnerCenter:CatalogDraftTermCycles.
    /// </summary>
    public int ItemsSkipped { get; set; }

    /// <summary>
    /// CATALOG-SYNC-02: untouched drafts the catalog sync itself created, whose term and billing cycle are no longer allowed,
    /// that this run removed (soft delete, audited).
    /// </summary>
    public int ItemsCleaned { get; set; }

    /// <summary>API instance whose in-process queue holds this work; recovery only touches it once that instance is gone.</summary>
    public Guid? OwnerInstanceId { get; set; }

    /// <summary>Sanitized error summary: status and error codes only, never response bodies or tokens.</summary>
    public string? Error { get; set; }
}
