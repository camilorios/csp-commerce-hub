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
    /// (SUBS-NEW-01). Read-only; runs only when the integration is enabled.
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

    public PartnerCenterWriteOptions Writes { get; set; } = new();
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

    /// <summary>Customer tenant IDs that may receive live writes. Required (non-empty) in Live mode.</summary>
    public string[]? TenantAllowlist { get; set; }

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
    [Range(1, Domain.CancellationWindow.MicrosoftHours)]
    public int CancellationWindowHours { get; set; } = Domain.CancellationWindow.DefaultPortalHours;

    public TimeSpan CancellationWindow => TimeSpan.FromHours(Math.Clamp(CancellationWindowHours, 1, Domain.CancellationWindow.MicrosoftHours));

    public bool IsTenantAllowed(Guid tenantId) =>
        TenantAllowlist?.Any(t => Guid.TryParse(t, out var g) && g == tenantId) == true;
}
