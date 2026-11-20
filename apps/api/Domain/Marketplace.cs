namespace CspCommerce.Api.Domain;

public class ProductCategory : Entity
{
    public required string Name { get; set; }

    /// <summary>URL-safe unique key, e.g. <c>microsoft-365</c>.</summary>
    public required string Slug { get; set; }

    public int SortOrder { get; set; }

    /// <summary>Plans are base licenses (Business, Enterprise…); add-ons extend a plan (Security, Copilot…).</summary>
    public CategoryGroup Group { get; set; } = CategoryGroup.Plan;
}

public enum CategoryGroup
{
    Plan,
    AddOn,
}

public enum CatalogItemKind
{
    Microsoft365License,
    AzurePlan,
    AzureReservation,
    Software,

    /// <summary>The partner's own service (e.g. managed services); sold and billed by the partner, never sent to Partner Center.</summary>
    ManagedService,
}

/// <summary>
/// MANAGED-01: the Microsoft service line a managed-services plan administers. A customer has at most one active plan per
/// line, so it can hold a Microsoft 365 plan, an Azure plan, or one of each.
/// </summary>
public enum ManagedServiceLine
{
    /// <summary>The licensing tenant: Microsoft 365 and every other license-based subscription (not Azure).</summary>
    Microsoft365,

    /// <summary>Azure cloud services (Azure plan consumption, reservations and savings plans).</summary>
    Azure,
}

/// <summary>How the customer price of a catalog item is set.</summary>
public enum CatalogPricingModel
{
    /// <summary>A unit price per license and billing period: cost + margin, a fixed list price or a customer price.</summary>
    PerUnit,

    /// <summary>
    /// MANAGED-01: a percentage of what the customer is billed in the month's statement of account for one service line
    /// (<see cref="CatalogItem.PercentBase"/>). The amount is only known when the statement is generated.
    /// </summary>
    PercentOfStatement,
}

/// <summary>
/// Internal marketplace item. Owns name, pricing and visibility; the Partner Center identifiers are an internal
/// mapping used at provisioning time and are never exposed to customers.
/// </summary>
public class CatalogItem : Entity
{
    public required string Sku { get; set; }
    public required string Name { get; set; }
    public string? Description { get; set; }
    public Guid CategoryId { get; set; }
    public ProductCategory? Category { get; set; }
    public CatalogItemKind Kind { get; set; }

    /// <summary>ISO 8601 term, e.g. P1M or P1Y.</summary>
    public string? TermDuration { get; set; }

    /// <summary>monthly | annual | none</summary>
    public string? BillingCycle { get; set; }

    /// <summary>Partner cost per unit in USD. Never shown to customers.</summary>
    public decimal CostUsd { get; set; }

    /// <summary>Default margin over cost, in percent.</summary>
    public decimal DefaultMarginPercent { get; set; }

    public int MinQuantity { get; set; } = 1;
    public int MaxQuantity { get; set; } = 10000;
    public bool IsPublished { get; set; }

    /// <summary>Fixed list price in USD; when set it replaces cost + default margin for customers without an override.</summary>
    public decimal? FixedListPriceUsd { get; set; }

    /// <summary>When false, the item is visible only to the organizations in <see cref="CatalogItemAudience"/>.</summary>
    public bool PublishToAllCustomers { get; set; } = true;

    /// <summary>Marketing ribbon such as "Más vendido".</summary>
    public string? Badge { get; set; }

    /// <summary>Short "ideal para" sentence shown on featured cards.</summary>
    public string? BestFor { get; set; }

    /// <summary>Key features shown as a checklist on the card.</summary>
    public List<string> Highlights { get; set; } = [];

    /// <summary>Shown in the "most popular plans" row of the marketplace.</summary>
    public bool IsFeatured { get; set; }

    /// <summary>Priced per engagement: customers request a quote instead of adding it to the cart.</summary>
    public bool IsQuoteOnly { get; set; }

    public bool IsPartnerService => Kind == CatalogItemKind.ManagedService;

    /// <summary>MANAGED-01: per unit (default) or a percentage of the monthly statement of account.</summary>
    public CatalogPricingModel PricingModel { get; set; } = CatalogPricingModel.PerUnit;

    /// <summary>MANAGED-01: the service line a managed-services plan belongs to (one active plan per line and customer).</summary>
    public ManagedServiceLine? ServiceLine { get; set; }

    /// <summary>MANAGED-01: percentage charged (e.g. 10 for 10 %) when <see cref="PricingModel"/> is a percentage.</summary>
    public decimal? PercentOfStatement { get; set; }

    /// <summary>
    /// MANAGED-01: which part of the statement the percentage applies to; null means the plan's own <see cref="ServiceLine"/>
    /// (Microsoft 365 → license charges, Azure → Azure charges). Kept separate so the base can be configured per plan.
    /// </summary>
    public ManagedServiceLine? PercentBase { get; set; }

    public bool IsPercentPriced => PricingModel == CatalogPricingModel.PercentOfStatement;

    /// <summary>The part of the statement a percentage plan is calculated on.</summary>
    public ManagedServiceLine? EffectivePercentBase => PercentBase ?? ServiceLine;

    /// <summary>Why a PlatformAdmin allowed this price below cost; null when the price covers the cost.</summary>
    public string? BelowCostJustification { get; set; }


    public string? PartnerCenterProductId { get; set; }
    public string? PartnerCenterSkuId { get; set; }
    public string? PartnerCenterAvailabilityId { get; set; }

    public const int MicrosoftNameMaxLength = 200;
    public const int UnavailableReasonMaxLength = 300;

    /// <summary>
    /// CATALOG-SYNC-01: the SKU's name in Partner Center, as the catalog sync last read it. <see cref="Name"/> follows it
    /// only while the partner has not renamed the item (Name equal to the previous Microsoft name).
    /// </summary>
    public string? MicrosoftName { get; set; }

    /// <summary>
    /// CATALOG-SYNC-01: since when Partner Center no longer offers this product, SKU, term and billing cycle (the catalog
    /// sync marks it, never deletes it). While set, customers cannot see or buy it; null when it is available.
    /// </summary>
    public DateTimeOffset? UnavailableSince { get; set; }

    /// <summary>CATALOG-SYNC-01: why the sync marked it unavailable (technical, for the partner).</summary>
    public string? UnavailableReason { get; set; }
}

/// <summary>
/// One row of the Partner Center license-based (NCE) price list, uploaded by the partner. Gives the partner's
/// cost (UnitPrice) and Microsoft's suggested retail price (ERP) per product, SKU, term and billing plan.
/// </summary>
public class PriceListEntry : Entity
{
    public required string Market { get; set; }
    public required string Currency { get; set; }
    public required string ProductId { get; set; }
    public required string SkuId { get; set; }
    public required string ProductTitle { get; set; }
    public required string SkuTitle { get; set; }
    public string? TermDuration { get; set; }

    /// <summary>monthly | annual | triennial | none, matching catalog item billing cycles.</summary>
    public string? BillingCycle { get; set; }

    public string? Segment { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal? ErpPrice { get; set; }
    public DateTimeOffset? EffectiveStartDate { get; set; }
    public DateTimeOffset? EffectiveEndDate { get; set; }
}

public enum QuoteStatus
{
    New,
    InProgress,
    Won,
    Lost,
}

/// <summary>A customer's request for professional services (use-case implementation or a per-engagement plan).</summary>
public class QuoteRequest : Entity
{
    public Guid OrganizationId { get; set; }
    public required string Subject { get; set; }
    public string? Details { get; set; }
    public int? UserCount { get; set; }

    /// <summary>Where it came from, e.g. "use-case:device-management" or "catalog:MS-M365-VIP".</summary>
    public string? Source { get; set; }

    public QuoteStatus Status { get; set; } = QuoteStatus.New;
    public Guid? RequestedBy { get; set; }
    public string? RequestedByName { get; set; }
}

/// <summary>Organization allowed to see an item published to selected customers only.</summary>
public class CatalogItemAudience : Entity
{
    public Guid CatalogItemId { get; set; }
    public Guid OrganizationId { get; set; }
}

/// <summary>Customer-specific price: either a margin override or a fixed unit price (fixed wins).</summary>
public class CustomerPrice : Entity
{
    public Guid OrganizationId { get; set; }
    public Guid CatalogItemId { get; set; }
    public decimal? MarginPercent { get; set; }
    public decimal? FixedUnitPriceUsd { get; set; }

    /// <summary>Why a PlatformAdmin allowed this price below cost; null when the price covers the cost.</summary>
    public string? BelowCostJustification { get; set; }

}

/// <summary>Exchange rate with an effective date, e.g. Colombian TRM. Rates are recorded, never fetched implicitly.</summary>
public class ExchangeRate : Entity
{
    public required string FromCurrency { get; set; }
    public required string ToCurrency { get; set; }
    public decimal Rate { get; set; }
    public DateOnly EffectiveDate { get; set; }
    public required string Source { get; set; }
}

public enum OrderStatus
{
    Draft,
    PendingCustomerApproval,
    PendingPartnerReview,
    Approved,
    Rejected,
    Cancelled,
    Provisioning,
    Provisioned,
    ProvisioningFailed,
}

public enum OrderLineKind
{
    NewSubscription,
    QuantityChange,
    Cancellation,
}

public sealed class OrderWorkflowException(string message) : Exception(message);

/// <summary>
/// Purchase request. Approval only records intent: nothing is provisioned in Partner Center until the
/// provisioning stage (Sprint 4) exists and is explicitly enabled.
/// </summary>
public class Order : Entity
{
    public Guid OrganizationId { get; set; }
    public required string Number { get; set; }
    public OrderStatus Status { get; set; } = OrderStatus.Draft;
    public List<OrderLine> Lines { get; set; } = [];

    public DateTimeOffset? SubmittedAt { get; set; }
    public Guid? SubmittedBy { get; set; }
    public DateTimeOffset? CustomerApprovedAt { get; set; }
    public Guid? CustomerApprovedBy { get; set; }
    public DateTimeOffset? PartnerReviewedAt { get; set; }
    public Guid? PartnerReviewedBy { get; set; }
    public string? RejectionReason { get; set; }

    public decimal TotalUsd { get; set; }
    /// <summary>ISO 4217 code of <see cref="TotalLocal"/>; null when the platform operates in USD only.</summary>
    public string? LocalCurrency { get; set; }

    public decimal? TotalLocal { get; set; }
    public decimal? ExchangeRateUsed { get; set; }
    public DateOnly? ExchangeRateDate { get; set; }

    /// <summary>
    /// When and by whom the purchase conditions were accepted at submission (CART-TERMS-01): billing frequency, term,
    /// licenses and the cancellation window of each term line (6 days in the portal since SUBS-QTY-01). Kept for audit.
    /// </summary>
    public DateTimeOffset? PurchaseTermsAcceptedAt { get; set; }

    public Guid? PurchaseTermsAcceptedBy { get; set; }

    /// <summary>Version of the conditions text the user accepted (<see cref="PurchaseTerms.Version"/>).</summary>
    public string? PurchaseTermsVersion { get; set; }

    /// <summary>
    /// SYNC-ONLINE-01: approved by the customer's own confirmation (PartnerCenter:Writes:SelfServiceDirectExecution)
    /// instead of the partner's review, and sent to Partner Center right away.
    /// </summary>
    public bool SelfServiceApproved { get; set; }

    /// <summary>
    /// SYNC-ONLINE-01: why an order of a customer could not be executed directly (a safeguard code such as
    /// provisioning-tenant-not-allowed); it then waits for the partner's review as before. Null otherwise.
    /// </summary>
    public string? SelfServiceHoldCode { get; set; }

    private void Require(params OrderStatus[] allowed)
    {
        if (!allowed.Contains(Status))
        {
            throw new OrderWorkflowException($"Order is {Status}; expected {string.Join(" or ", allowed)}.");
        }
    }

    public void EnsureEditable() => Require(OrderStatus.Draft);

    /// <summary>A customer admin's own submission skips customer approval; a user's needs an admin.</summary>
    public void Submit(Guid actor, bool actorIsCustomerAdmin, DateTimeOffset now)
    {
        Require(OrderStatus.Draft);
        if (Lines.Count == 0)
        {
            throw new OrderWorkflowException("Cannot submit an empty order.");
        }
        SubmittedAt = now;
        SubmittedBy = actor;
        Status = actorIsCustomerAdmin ? OrderStatus.PendingPartnerReview : OrderStatus.PendingCustomerApproval;
        if (actorIsCustomerAdmin)
        {
            CustomerApprovedAt = now;
            CustomerApprovedBy = actor;
        }
    }

    public void ApproveAsCustomer(Guid actor, DateTimeOffset now)
    {
        Require(OrderStatus.PendingCustomerApproval);
        // Segregation of duties: the submitter cannot approve their own request.
        if (actor == SubmittedBy)
        {
            throw new OrderWorkflowException("The submitter cannot approve their own order.");
        }
        CustomerApprovedAt = now;
        CustomerApprovedBy = actor;
        Status = OrderStatus.PendingPartnerReview;
    }

    public void ApproveAsPartner(Guid actor, DateTimeOffset now)
    {
        Require(OrderStatus.PendingPartnerReview);
        PartnerReviewedAt = now;
        PartnerReviewedBy = actor;
        Status = OrderStatus.Approved;
    }

    /// <summary>SYNC-ONLINE-01: the customer's confirmation stands in for the partner's review (self-service direct execution).</summary>
    public void ApproveBySelfService(DateTimeOffset now)
    {
        Require(OrderStatus.PendingPartnerReview);
        PartnerReviewedAt = now;
        PartnerReviewedBy = null;
        SelfServiceApproved = true;
        SelfServiceHoldCode = null;
        Status = OrderStatus.Approved;
    }

    public const int MinRejectionReasonLength = 10;

    public void Reject(Guid actor, bool byPartner, string reason, DateTimeOffset now)
    {
        // The customer sees the reason, so it has to say something (Diagnóstico BE-12).
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length < MinRejectionReasonLength)
        {
            throw new OrderWorkflowException($"A rejection reason of at least {MinRejectionReasonLength} characters is required.");
        }
        Require(byPartner ? OrderStatus.PendingPartnerReview : OrderStatus.PendingCustomerApproval);
        if (byPartner)
        {
            PartnerReviewedAt = now;
            PartnerReviewedBy = actor;
        }
        RejectionReason = reason.Trim();
        Status = OrderStatus.Rejected;
    }

    public void StartProvisioning()
    {
        Require(OrderStatus.Approved, OrderStatus.ProvisioningFailed);
        Status = OrderStatus.Provisioning;
    }

    public void CompleteProvisioning(bool allSucceeded)
    {
        Require(OrderStatus.Provisioning);
        Status = allSucceeded ? OrderStatus.Provisioned : OrderStatus.ProvisioningFailed;
    }

    public void Cancel()
    {
        Require(OrderStatus.Draft, OrderStatus.PendingCustomerApproval, OrderStatus.PendingPartnerReview);
        Status = OrderStatus.Cancelled;
    }
}

/// <summary>
/// Purchase conditions the customer accepts before submitting an order with term licenses (CART-TERMS-01). NCE lets a
/// purchase be cancelled within 7 calendar days (168 hours) with a prorated refund; the portal closes its own window
/// earlier, 6 days (144 hours) by default, as a safety margin (SUBS-QTY-01, <see cref="CancellationWindow"/>). After it the
/// purchase cannot be cancelled or reduced. Consumption offers (Azure plan) and the partner's own services have no term
/// and need no acceptance.
/// </summary>
public static class PurchaseTerms
{
    /// <summary>
    /// Bump when the conditions text in the portal changes in substance. <c>nce-6d-2026-11</c> (SUBS-QTY-01): the portal's
    /// 6-day window; orders accepted before it keep <c>nce-7d-2026-11</c>.
    /// </summary>
    public const string Version = "nce-6d-2026-11";

    /// <summary>Lines that commit the customer to a term: new term licenses and license increases.</summary>
    public static bool IsTermCommitment(OrderLine line) =>
        !string.IsNullOrWhiteSpace(line.TermDuration) &&
        !string.Equals(BillingCycles.Normalize(line.BillingCycle), BillingCycles.OneTime, StringComparison.Ordinal) &&
        (line.Kind == OrderLineKind.NewSubscription ||
         (line.Kind == OrderLineKind.QuantityChange && line.Quantity > (line.PreviousQuantity ?? 0)));

    public static bool AreRequired(Order order) => order.Lines.Where(l => !l.IsDeleted).Any(IsTermCommitment);
}

public class OrderLine : Entity
{
    public Guid OrderId { get; set; }
    public OrderLineKind Kind { get; set; }
    public Guid CatalogItemId { get; set; }

    /// <summary>For quantity changes: the subscription being changed.</summary>
    public Guid? TargetSubscriptionId { get; set; }

    /// <summary>New subscriptions: quantity to buy. Quantity changes: the requested new total quantity.</summary>
    public int Quantity { get; set; }

    /// <summary>Quantity changes: quantity at request time, for the price delta.</summary>
    public int? PreviousQuantity { get; set; }

    /// <summary>Price per unit for one billing period of <see cref="BillingCycle"/> (a month, a year or three years).</summary>
    public decimal UnitPriceUsd { get; set; }

    /// <summary>Charge delta for one billing period of this line's cycle; negative for reductions.</summary>
    public decimal LineTotalUsd { get; set; }

    // Snapshot of the catalog item when the line was added (refreshed at submission): an order must stay readable and
    // immutable even if the item is renamed or unpublished later (Diagnóstico BE-01).
    public string? ItemName { get; set; }
    public string? Sku { get; set; }
    public string? TermDuration { get; set; }
    public string? BillingCycle { get; set; }

    /// <summary>MANAGED-01: snapshot of a percentage plan's rate (e.g. 15); null for per-unit items and older lines.</summary>
    public decimal? PercentOfStatement { get; set; }

    /// <summary>MANAGED-01: snapshot of the service line a percentage plan's rate applies to.</summary>
    public ManagedServiceLine? PercentBase { get; set; }

    /// <summary>MANAGED-01: snapshot of the managed-services plan's service line.</summary>
    public ManagedServiceLine? ServiceLine { get; set; }

    public void SnapshotItem(CatalogItem item)
    {
        ItemName = item.Name;
        Sku = item.Sku;
        TermDuration = item.TermDuration;
        BillingCycle = item.BillingCycle;
        PercentOfStatement = item.IsPercentPriced ? item.PercentOfStatement : null;
        PercentBase = item.IsPercentPriced ? item.EffectivePercentBase : null;
        ServiceLine = item.Kind == CatalogItemKind.ManagedService ? item.ServiceLine : null;
    }
}

/// <summary>Billing cycles as charged: totals of different cycles are never added together (Diagnóstico P0-02).</summary>
public static class BillingCycles
{
    public const string Monthly = "monthly";
    public const string Annual = "annual";
    public const string Triennial = "triennial";
    public const string OneTime = "none";

    public static string Normalize(string? cycle) => cycle?.Trim().ToLowerInvariant() switch
    {
        "monthly" => Monthly,
        "annual" => Annual,
        "triennial" => Triennial,
        _ => OneTime,
    };

    /// <summary>Months covered by one charge of the cycle; null for one-time charges.</summary>
    public static int? Months(string cycle) => cycle switch
    {
        Monthly => 1,
        Annual => 12,
        Triennial => 36,
        _ => null,
    };
}

public enum ProvisioningMode
{
    DryRun,
    Live,
}

public enum ProvisioningStatus
{
    Pending,
    InProgress,
    Succeeded,
    Accepted,
    DryRunCompleted,
    Failed,
    NeedsReconciliation,
}

/// <summary>
/// One Partner Center write for one order line. The record is persisted before anything is sent, carries a stable
/// request ID (idempotency) and, for purchases, the cart ID as soon as the cart exists, so a retry never buys twice.
/// </summary>
public class ProvisioningOperation : Entity
{
    /// <summary>API instance whose in-process queue holds this work; recovery only touches it once that instance is gone.</summary>
    public Guid? OwnerInstanceId { get; set; }

    public Guid OrderId { get; set; }
    public Guid OrderLineId { get; set; }
    public Guid OrganizationId { get; set; }
    public OrderLineKind Kind { get; set; }
    public ProvisioningMode Mode { get; set; }
    public ProvisioningStatus Status { get; set; } = ProvisioningStatus.Pending;
    public Guid RequestedBy { get; set; }

    /// <summary>Sent as MS-RequestId on every attempt of the write.</summary>
    public Guid RequestId { get; set; } = Guid.NewGuid();

    /// <summary>
    /// PROV-AUTO-02: idempotency key of the order line's purchase, shared by every operation (retry) of the line and sent as
    /// MS-RequestId when the cart is created, so a cart whose creation response was lost is not created twice.
    /// Null on operations created before PROV-AUTO-02 (their cart was created with <see cref="RequestId"/>).
    /// </summary>
    public Guid? IdempotencyKey { get; set; }

    public string? CartId { get; set; }
    public string? PartnerCenterOrderId { get; set; }
    public string? PartnerCenterSubscriptionId { get; set; }

    /// <summary>Exact body that was (or, in dry run, would have been) sent. Contains catalog IDs and quantities only.</summary>
    public string? RequestPayload { get; set; }

    public int Attempts { get; set; }
    public string? Error { get; set; }

    public const int FailureCodeMaxLength = 64;
    public const int PartnerCenterErrorMaxLength = 4000;

    /// <summary>
    /// PROV-AVAIL-01: stable reason of a failure (a <see cref="Provisioning.ProvisioningFailureCodes"/> value) so the portal
    /// can explain it in the user's language; null when the operation did not fail or the reason has no code.
    /// </summary>
    public string? FailureCode { get; set; }

    /// <summary>
    /// PROV-AVAIL-01: what Partner Center answered the last time it rejected this operation, as JSON
    /// (<see cref="Provisioning.PartnerCenterErrorDetail"/>): HTTP status, code, description, request ID and the cart's line
    /// errors (<c>lineItems[].error</c>). Never holds tokens or secrets.
    /// </summary>
    public string? PartnerCenterError { get; set; }

    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }

    /// <summary>SYNC-ONLINE-01: what started this write (manual from the console, automatic on approval, or self-service).</summary>
    public ProvisioningTrigger Trigger { get; set; } = ProvisioningTrigger.Manual;

    /// <summary>
    /// SYNC-ONLINE-01: when (Unix ms) the pending reconciler reads the affected subscription again to confirm Partner Center
    /// reflects this write (202 accepted, or a read that did not show it yet). Null when nothing is left to confirm.
    /// Stored as a number so the claim (a conditional update) is portable to SQLite and PostgreSQL.
    /// </summary>
    public long? SourceCheckDueAtMs { get; set; }

    /// <summary>How many confirmation reads were made (drives the backoff).</summary>
    public int SourceChecks { get; set; }

    /// <summary>When a read of Partner Center showed the result of this write.</summary>
    public DateTimeOffset? SourceConfirmedAt { get; set; }
}

/// <summary>SYNC-ONLINE-01: what started a provisioning operation.</summary>
public enum ProvisioningTrigger
{
    /// <summary>A platform admin pressed "Aprovisionar en Microsoft" (console).</summary>
    Manual,

    /// <summary>The partner's approval with PartnerCenter:Writes:AutoProvision.</summary>
    AutoOnApproval,

    /// <summary>The customer's own confirmation with PartnerCenter:Writes:SelfServiceDirectExecution.</summary>
    SelfService,
}

/// <summary>
/// PROV-AUTO-02: when a platform feature flag was first seen on (e.g. AutoProvision). Work created before it is never
/// picked up automatically; the row is removed when the flag is turned off, so turning it on again starts a new cutoff.
/// </summary>
public class FeatureActivation
{
    public required string Key { get; set; }
    public DateTimeOffset ActivatedAt { get; set; }
}
