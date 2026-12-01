using System.ComponentModel.DataAnnotations;

namespace CspCommerce.Api.PartnerCenter;

public sealed class PartnerCenterOptions
{
    public const string Section = "PartnerCenter";
    public const string Scope = "https://api.partnercenter.microsoft.com/.default";

    /// <summary>Off by default: sync endpoints return 503 until an approved app registration is configured.</summary>
    public bool Enabled { get; set; }

    [Required, Url]
    public string BaseUrl { get; set; } = "https://api.partnercenter.microsoft.com/v1/";

    /// <summary>Partner's Entra tenant ID that owns the Partner Center app registration.</summary>
    public string? TenantId { get; set; }

    public string? ClientId { get; set; }

    /// <summary>
    /// Client ID of a user-assigned managed identity trusted by the app registration through a federated credential.
    /// When set, tokens are obtained without any secret: the managed identity's token is the client assertion.
    /// </summary>
    public string? ManagedIdentityClientId { get; set; }

    /// <summary>Only for local development, supplied from user secrets. Never configure in Azure.</summary>
    public string? ClientSecret { get; set; }

    /// <summary>
    /// Optional allowlist of customer tenant IDs for subscription sync. When set, only these customers' subscriptions
    /// are read (used to validate the integration against a test customer before syncing everyone).
    /// </summary>
    public string[]? SubscriptionSyncTenantIds { get; set; }

    [Range(1, 500)]
    public int CustomerPageSize { get; set; } = 100;

    /// <summary>Customers whose subscriptions are fetched concurrently. Kept modest to stay well within Partner Center throttling.</summary>
    [Range(1, 16)]
    public int SubscriptionSyncParallelism { get; set; } = 4;

    [Range(0, 10)]
    public int MaxRetries { get; set; } = 5;

    public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromSeconds(1);

    public TimeSpan MaxRetryDelay { get; set; } = TimeSpan.FromSeconds(60);

    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(100);

    /// <summary>
    /// How often purchases that Partner Center has not listed yet are read by ID to clear their "syncing" state
    /// (SUBS-NEW-01), once the fast backoff of the pending reconciler (<see cref="OnlineSyncOptions.PendingMaxAge"/>) is
    /// over: Microsoft can take up to 4 hours to list a purchase. Read-only; runs only when the integration is enabled.
    /// </summary>
    public TimeSpan PendingSubscriptionCheckInterval { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// The partner's CSP market (ISO 3166-1 alpha-2). Customer sync assigns it to every Partner Center-linked organization,
    /// because the customer list does not include an address. Guatemala deployments use GT.
    /// </summary>
    [Required, RegularExpression("^[A-Za-z]{2}$")]
    public string DefaultCountryCode { get; set; } = "GT";

    /// <summary>Catalog views to sync, e.g. OnlineServices (includes NCE) and MicrosoftAzure.</summary>
    public string[] CatalogTargetViews { get; set; } = ["OnlineServices", "MicrosoftAzure"];

    public string[] CatalogCountries { get; set; } = ["GT"];

    /// <summary>
    /// CATALOG-SYNC-02: the term/billing-cycle combinations the catalog sync may create drafts for, as <c>TERM/cycle</c>
    /// (e.g. <c>P1Y/monthly</c>). Accepts an array (<c>PartnerCenter__CatalogDraftTermCycles__0</c>, <c>__1</c>…) or one
    /// comma-separated value (<c>PartnerCenter__CatalogDraftTermCycles=P1Y/monthly,P1M/monthly</c>). Null or empty means
    /// <see cref="CatalogDraftTerms.Default"/>. Only new drafts are limited: existing items keep syncing whatever their term.
    /// No default on the array itself, so configuration replaces the list instead of appending to it.
    /// </summary>
    public string[]? CatalogDraftTermCycles { get; set; }

    public PartnerCenterWriteOptions Writes { get; set; } = new();

    /// <summary>
    /// PLAN-TAGS-01: when the customer list carries no tags, how many customers are read one by one at a time to get them
    /// (0 = never: the tags stay unknown and no plan is reconciled from them).
    /// </summary>
    [Range(0, 20)]
    public int CustomerTagsReadParallelism { get; set; } = 5;

    /// <summary>SYNC-ONLINE-01: near-real-time mirroring of subscriptions (read-only).</summary>
    public OnlineSyncOptions OnlineSync { get; set; } = new();
}

/// <summary>
/// SYNC-ONLINE-01: keeps "Mis suscripciones" close to Partner Center without a manual sync. Everything here only READS
/// Partner Center: an immediate read after each write, a reconciler for writes Partner Center completes asynchronously,
/// a periodic incremental sync, and the customer's "Actualizar" button.
/// </summary>
public sealed class OnlineSyncOptions
{
    public const string Section = "PartnerCenter:OnlineSync";

    /// <summary>Minutes between scheduled subscription syncs of the customers that use the portal. 0 turns it off.</summary>
    [Range(0, 1440)]
    public int SubscriptionIntervalMinutes { get; set; } = 15;

    /// <summary>Hours between scheduled customer syncs. 0 turns it off.</summary>
    [Range(0, 720)]
    public int CustomersIntervalHours { get; set; } = 24;

    /// <summary>Hours between scheduled catalog (products) syncs. 0 turns it off.</summary>
    [Range(0, 720)]
    public int ProductsIntervalHours { get; set; } = 24;

    /// <summary>
    /// CATALOG-SYNC-01: hours between automatic catalog syncs (IDs, names, Microsoft cost and availability of the catalog
    /// items, and new offers as drafts); 0 turns it off. Read-only towards Partner Center.
    /// </summary>
    public int CatalogIntervalHours { get; set; } = 24;

    /// <summary>
    /// When true (default) the scheduled subscription sync only reads customers with portal activity (at least one member);
    /// <see cref="PartnerCenterOptions.SubscriptionSyncTenantIds"/>, when set, always limits it further.
    /// </summary>
    public bool ActiveTenantsOnly { get; set; } = true;

    /// <summary>How often the scheduler checks whether a run is due.</summary>
    public TimeSpan SchedulerTick { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>Turns the pending reconciler off (tests drive it explicitly). On by default.</summary>
    public bool PendingReconcilerEnabled { get; set; } = true;

    /// <summary>How often the pending reconciler looks for writes whose result Partner Center has not shown yet.</summary>
    public TimeSpan PendingPollInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Wait before each confirmation read of a pending write, comma-separated (the last value repeats until
    /// <see cref="PendingMaxAge"/>). A string rather than an array so configuration replaces it instead of appending.
    /// </summary>
    public string PendingBackoff { get; set; } = "00:00:30,00:01:00,00:02:00,00:05:00,00:10:00,00:15:00";

    /// <summary>After this long a pending write is left to the periodic sync (and purchases to PendingSubscriptionCheckInterval).</summary>
    public TimeSpan PendingMaxAge { get; set; } = TimeSpan.FromHours(1);

    /// <summary>
    /// CHANGELOG-APPLIED-01: for this long after a write the reconciler could not confirm ("No confirmado"), a sync that sees
    /// its result still records it as "Aplicado" (instead of a change detected in Microsoft).
    /// </summary>
    public TimeSpan LateConfirmationWindow { get; set; } = TimeSpan.FromDays(7);

    /// <summary>The customer's "Actualizar" can start one sync of their organization this often.</summary>
    public TimeSpan CustomerRefreshCooldown { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>Told to the customer: how long a change sent to Microsoft can take to show ("hasta X minutos").</summary>
    [Range(1, 240)]
    public int ExpectedPropagationMinutes { get; set; } = 5;

    /// <summary>The portal re-reads "Mis suscripciones" this often while a change is pending...</summary>
    [Range(2, 300)]
    public int PortalPollSeconds { get; set; } = 10;

    /// <summary>...for at most this many minutes.</summary>
    [Range(1, 120)]
    public int PortalPollMaxMinutes { get; set; } = 5;

    /// <summary>The wait before confirmation read number <paramref name="attempt"/> (0-based).</summary>
    public TimeSpan BackoffFor(int attempt)
    {
        var steps = (PendingBackoff ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(v => TimeSpan.TryParse(v, System.Globalization.CultureInfo.InvariantCulture, out var t) && t > TimeSpan.Zero ? t : (TimeSpan?)null)
            .OfType<TimeSpan>().ToArray();
        if (steps.Length == 0)
        {
            return TimeSpan.FromMinutes(1);
        }
        return steps[Math.Clamp(attempt, 0, steps.Length - 1)];
    }
}

public enum PartnerCenterWriteMode
{
    /// <summary>No provisioning at all (default).</summary>
    Disabled,

    /// <summary>Validate and record the exact payloads, but never send them.</summary>
    DryRun,

    /// <summary>Real purchases and changes in Partner Center, only for allowlisted customers.</summary>
    Live,
}

public sealed class PartnerCenterWriteOptions
{
    public PartnerCenterWriteMode Mode { get; set; } = PartnerCenterWriteMode.Disabled;

    /// <summary>
    /// Customer tenant IDs that may receive live writes. Required (non-empty) in Live mode. With
    /// <see cref="AllowActiveSelfServicePortals"/> the effective allowlist also takes the customers with an active
    /// self-service portal (<see cref="Provisioning.IPartnerCenterWriteAllowlist"/>).
    /// </summary>
    public string[]? TenantAllowlist { get; set; }

    /// <summary>
    /// PROV-AUTO-03: when true, activating a customer's self-service portal authorizes that customer: the effective write
    /// allowlist is <see cref="TenantAllowlist"/> plus the tenants of Active organizations whose portal is Active (the
    /// «Portales de autoservicio» state). Suspending the portal removes the authorization unless the tenant is in
    /// <see cref="TenantAllowlist"/>. Every other safeguard still applies (Live mode, Partner Center enabled, linked tenant,
    /// attestation, window, PROV-AUTO-02 age and cutoff, idempotency; cancellations follow
    /// <see cref="SelfServiceDirectCancellationMaxQuantity"/>). Off by
    /// default (env PartnerCenter__Writes__AllowActiveSelfServicePortals).
    /// </summary>
    public bool AllowActiveSelfServicePortals { get; set; }

    /// <summary>
    /// The partner's attestation required by the cart API (PartnerOnRecordAttestationAccepted). Must be set
    /// deliberately by the partner; live purchases are refused while false.
    /// </summary>
    public bool PartnerOnRecordAttestationAccepted { get; set; }

    /// <summary>
    /// PROV-AUTO-01: when true, a partner's approval of an order queues its live provisioning right away, but only when
    /// every safeguard above allows a live write for that customer (Live mode, allowlisted tenant, attestation).
    /// Otherwise the order stays approved and a platform admin can still provision it by hand. Off by default.
    /// </summary>
    public bool AutoProvision { get; set; }

    /// <summary>
    /// PROV-AUTO-02: automatic provisioning only takes orders submitted within this many hours of the partner's approval.
    /// An older order stays approved (code <c>provisioning-auto-order-too-old</c>) and a platform admin decides by hand.
    /// </summary>
    [Range(1, 720)]
    public int AutoProvisionMaxOrderAgeHours { get; set; } = 24;

    /// <summary>
    /// PROV-AUTO-02: optional explicit moment AutoProvision was turned on. Orders submitted before it are never provisioned
    /// automatically (code <c>provisioning-auto-order-predates-activation</c>). When unset, the API records the first
    /// moment it runs with AutoProvision on (table <c>feature_activations</c>) and forgets it when the flag is turned off.
    /// </summary>
    public DateTimeOffset? AutoProvisionEnabledAt { get; set; }

    /// <summary>
    /// SUBS-QTY-01: hours after a purchase during which the portal accepts cancellations and license reductions (144 h =
    /// 6 days). Microsoft allows 168 h; the difference is the safety margin also taken off Partner Center's
    /// cancellationAllowedUntilDate (see <see cref="Domain.CancellationWindow"/>).
    /// </summary>
    /// <summary>
    /// SYNC-ONLINE-01: when true, what a customer confirms in the self-service portal (buy, add or remove licenses, cancel)
    /// is approved by that confirmation and sent to Partner Center right away, without the partner's review. Every other
    /// safeguard still applies (Live mode, tenant allowlist, attestation, 6-day window, minimum one license, one pending
    /// change at a time, purchase terms, PROV-AUTO-02 idempotency and order age); when a live-write safeguard blocks it the
    /// order waits for the partner's review as before. A customer user's order still needs their customer admin. Off by
    /// default (env PARTNER_CENTER_SELF_SERVICE_DIRECT).
    /// </summary>
    public bool SelfServiceDirectExecution { get; set; }

    /// <summary>
    /// PROV-AUTO-03 (replaces QTY-REJECT-01's boolean SelfServiceDirectCancellation): with
    /// <see cref="SelfServiceDirectExecution"/>, a customer admin's cancellation of a subscription with at most this many
    /// licenses is executed right away by their confirmation; a subscription with more (quantity &gt; this value) waits for the
    /// partner's explicit approval (code <c>provisioning-cancellation-needs-partner-approval</c>). Counted per subscription,
    /// never added up across an order. 0 turns direct cancellations off (every cancellation waits for the partner, the old
    /// default). Every other safeguard still applies (Live, authorized tenant, 6-day window, idempotency, a customer user's
    /// request needs their admin). Env PartnerCenter__Writes__SelfServiceDirectCancellationMaxQuantity.
    /// </summary>
    [Range(0, 100_000)]
    public int SelfServiceDirectCancellationMaxQuantity { get; set; } = 100;

    [Range(1, Domain.CancellationWindow.MicrosoftHours)]
    public int CancellationWindowHours { get; set; } = Domain.CancellationWindow.DefaultPortalHours;

    public TimeSpan CancellationWindow => TimeSpan.FromHours(Math.Clamp(CancellationWindowHours, 1, Domain.CancellationWindow.MicrosoftHours));

    /// <summary>
    /// PLAN-TAGS-01: whether the Hub may write the customer's plan tags («M365 = Enterprise») in Partner Center. Off by
    /// default; even when on, every write also needs Live mode and an allowlisted tenant (<see cref="Provisioning.ProvisioningWriteGuard.CheckCustomerTags"/>).
    /// Microsoft Learn documents no API to write customer tags, so the default writer sends nothing and the console gets
    /// the task «Asignar etiqueta … en Partner Center» (variable de entorno PartnerCenter__Writes__CustomerTags).
    /// </summary>
    public bool CustomerTags { get; set; }

    public bool IsTenantAllowed(Guid tenantId) =>
        TenantAllowlist?.Any(t => Guid.TryParse(t, out var g) && g == tenantId) == true;
}
