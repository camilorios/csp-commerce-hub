namespace CspCommerce.Api.Domain;

public enum InvoiceIngestStatus
{
    NotIngested,
    Ingesting,
    Ingested,
    Failed,
}

/// <summary>What a running ingestion is doing now, shown in the console next to "Ingesting".</summary>
public enum InvoiceIngestStage
{
    /// <summary>Waiting in this instance's queue.</summary>
    Queued,

    /// <summary>Microsoft is preparing the asynchronous billed reconciliation export (Graph).</summary>
    WaitingForExport,

    /// <summary>Downloading the reconciliation (Microsoft's blobs or the uploaded file).</summary>
    Downloading,

    /// <summary>Reading and storing the lines (<see cref="PartnerInvoice.IngestProcessedLines"/> so far).</summary>
    Processing,
}

/// <summary>Where the reconciliation lines of an invoice came from.</summary>
public enum InvoiceSource
{
    /// <summary>Microsoft Graph billed reconciliation export (API v2), with the app permission PartnerBilling.Read.All.</summary>
    Graph,

    /// <summary>The reconciliation file Finance downloaded from Partner Center and uploaded in the console.</summary>
    Upload,
}

/// <summary>A Microsoft invoice to the partner (the partner's cost), discovered from Partner Center.</summary>
public class PartnerInvoice : Entity
{
    public required string InvoiceNumber { get; set; }
    public DateTimeOffset? InvoiceDate { get; set; }
    public DateTimeOffset? BillingPeriodStart { get; set; }
    public DateTimeOffset? BillingPeriodEnd { get; set; }
    public decimal TotalCharges { get; set; }
    public string? Currency { get; set; }
    public string? InvoiceType { get; set; }

    public InvoiceIngestStatus IngestStatus { get; set; } = InvoiceIngestStatus.NotIngested;

    /// <summary>Source of the current (or running) ingestion.</summary>
    public InvoiceSource Source { get; set; } = InvoiceSource.Graph;

    /// <summary>Name of the uploaded file, for <see cref="InvoiceSource.Upload"/>.</summary>
    public string? SourceFileName { get; set; }

    /// <summary>API instance whose in-process queue holds this work; recovery only touches it once that instance is gone.</summary>
    public Guid? OwnerInstanceId { get; set; }

    /// <summary>Correlation id of the current (or last) ingestion attempt: in every log line and in the error shown.</summary>
    public Guid? IngestAttemptId { get; set; }

    /// <summary>Stage of the running ingestion; null when it is not running.</summary>
    public InvoiceIngestStage? IngestStage { get; set; }

    /// <summary>Lines read so far by the running ingestion.</summary>
    public int IngestProcessedLines { get; set; }

    /// <summary>
    /// Last sign of life of the running ingestion (queued, each export poll, each batch). An ingestion without progress
    /// for <see cref="Billing.BillingOptions.StaleIngestAfter"/> is released as failed so it can be retried.
    /// </summary>
    public DateTimeOffset? IngestProgressAt { get; set; }

    /// <summary>Manifest eTag of the last ingestion; Microsoft changes it when the billing data changes.</summary>
    public string? ManifestETag { get; set; }

    public int LineCount { get; set; }
    public DateTimeOffset? IngestedAt { get; set; }
    public string? Error { get; set; }
}

/// <summary>
/// One line of Microsoft's billed reconciliation file (new commerce), stored as delivered. High-volume and
/// replaced on re-ingestion, so it is not an audited <see cref="Entity"/>.
/// </summary>
public class ReconciliationLine
{
    public long Id { get; set; }
    public Guid PartnerInvoiceId { get; set; }
    public Guid CustomerTenantId { get; set; }

    /// <summary>Resolved from <see cref="CustomerTenantId"/>; null when the customer is not synced.</summary>
    public Guid? OrganizationId { get; set; }

    public string? CustomerName { get; set; }
    public string? OrderId { get; set; }
    public string? ProductId { get; set; }
    public string? SkuId { get; set; }
    public string? AvailabilityId { get; set; }
    public string? ProductName { get; set; }
    public string? SubscriptionId { get; set; }
    public string? ChargeType { get; set; }
    public string? TermAndBillingCycle { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal EffectiveUnitPrice { get; set; }
    public decimal BillableQuantity { get; set; }
    public decimal Subtotal { get; set; }
    public decimal TaxTotal { get; set; }
    public decimal Total { get; set; }
    public string? Currency { get; set; }
    public DateTimeOffset? ChargeStartDate { get; set; }
    public DateTimeOffset? ChargeEndDate { get; set; }
    public string? CreditReasonCode { get; set; }
    public string? ReferenceId { get; set; }
}

public enum StatementStatus
{
    Draft,
    Approved,

    /// <summary>Certified by an authorized FEL provider (SAT Guatemala). Only then is it a fiscal document.</summary>
    Issued,
    Voided,
}

public enum StatementLineKind
{
    Charge,
    Adjustment,
}

/// <summary>How a statement line is grouped on the customer's monthly invoice.</summary>
public enum StatementLineCategory
{
    License,
    AzureConsumption,
    Adjustment,

    /// <summary>MANAGED-01: the partner's managed-services plans, a percentage of the license or Azure charges.</summary>
    ManagedService,
}

public static class BillingCategories
{
    /// <summary>Microsoft's Azure plan product (consumption billed in arrears).</summary>
    public const string AzurePlanProductId = "DZH318Z0BPS6";

    /// <summary>Azure plan usage, reservations and savings plans are Azure; everything else is a license.</summary>
    public static StatementLineCategory Classify(string? productId, string? productName) =>
        string.Equals(productId, AzurePlanProductId, StringComparison.OrdinalIgnoreCase) ||
        (productName?.Contains("Azure", StringComparison.OrdinalIgnoreCase) ?? false)
            ? StatementLineCategory.AzureConsumption
            : StatementLineCategory.License;
}

/// <summary>
/// What the partner bills one customer for one Microsoft invoice period. It is NOT a fiscal invoice until an
/// authorized FEL certifier returns an authorization (see ADR 0003).
/// </summary>
public class CustomerStatement : Entity
{
    public Guid OrganizationId { get; set; }
    public Guid PartnerInvoiceId { get; set; }
    public required string Number { get; set; }
    public StatementStatus Status { get; set; } = StatementStatus.Draft;
    public required string Currency { get; set; }
    public decimal CostUsd { get; set; }
    public decimal RevenueUsd { get; set; }
    public decimal MarginUsd => RevenueUsd - CostUsd;
    public int UnmappedLineCount { get; set; }

    /// <summary>Ingestion of the Microsoft invoice the charges were built from; approval requires the latest one.</summary>
    public DateTimeOffset? BasisIngestedAt { get; set; }

    public List<StatementLine> Lines { get; set; } = [];

    public Guid? ApprovedBy { get; set; }
    public DateTimeOffset? ApprovedAt { get; set; }

    public string? FiscalProvider { get; set; }
    public string? FiscalAuthorizationNumber { get; set; }
    public string? FiscalSeries { get; set; }
    public string? FiscalNumber { get; set; }
    public DateTimeOffset? FiscalCertifiedAt { get; set; }

    public void RecalculateTotals()
    {
        CostUsd = Lines.Where(l => !l.IsDeleted).Sum(l => l.CostUsd);
        RevenueUsd = Lines.Where(l => !l.IsDeleted).Sum(l => l.RevenueUsd);
    }

    /// <summary>A null actor means the monthly import published it automatically (Billing:AutoImport:PublishStatements).</summary>
    public void Approve(Guid? actor, DateTimeOffset now)
    {
        if (Status != StatementStatus.Draft)
        {
            throw new InvalidOperationException($"Statement is {Status}; only drafts can be approved.");
        }
        Status = StatementStatus.Approved;
        ApprovedBy = actor;
        ApprovedAt = now;
    }
}

public class StatementLine : Entity
{
    public Guid StatementId { get; set; }
    public StatementLineKind Kind { get; set; }
    public StatementLineCategory Category { get; set; }
    public long? ReconciliationLineId { get; set; }
    public required string Description { get; set; }
    public string? SubscriptionId { get; set; }
    public decimal Quantity { get; set; }
    public decimal CostUsd { get; set; }
    public decimal RevenueUsd { get; set; }
    public DateTimeOffset? ChargeStartDate { get; set; }
    public DateTimeOffset? ChargeEndDate { get; set; }

    /// <summary>How the customer price was obtained: catalog item, customer price, fallback margin, or manual adjustment.</summary>
    public required string PricingBasis { get; set; }
}

public enum BillingImportTrigger
{
    Scheduled,
    Manual,
}

public enum BillingImportStatus
{
    Running,
    Succeeded,

    /// <summary>Nothing new: every invoice found was already imported, or Microsoft has not issued it yet.</summary>
    NoNewInvoices,
    CompletedWithErrors,
    Failed,
}

/// <summary>One execution of the monthly billing import (Partner Center → Graph reconciliation → statements).</summary>
public class BillingImportRun : Entity
{
    public BillingImportTrigger Trigger { get; set; }
    public BillingImportStatus Status { get; set; } = BillingImportStatus.Running;

    /// <summary>Billing month the run is for ("2026-10" for the invoice Microsoft issues in November).</summary>
    public required string Period { get; set; }

    /// <summary>Unique per scheduled attempt ("2026-10@2026-11-09"): at most one scheduled run per day, across replicas.</summary>
    public string? ScheduleKey { get; set; }

    public Guid? RequestedBy { get; set; }
    public Guid? OwnerInstanceId { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public int InvoicesFound { get; set; }
    public int InvoicesImported { get; set; }
    public int InvoicesSkipped { get; set; }
    public int InvoicesFailed { get; set; }
    public int StatementsGenerated { get; set; }
    public int StatementsPublished { get; set; }

    /// <summary>One line per invoice ("G016907411: importada, 4 líneas"), for the console.</summary>
    public string? Details { get; set; }

    public string? Error { get; set; }
}

/// <summary>
/// ADMIN-AUTOIMPORT-01: settings of the monthly import that Finance changes from the console. A single row; a null
/// value means "use the configuration" (Billing:AutoImport:*). The deployment's switches (Billing:Enabled,
/// PublishStatements, hour, lookback) stay in configuration.
/// </summary>
public class BillingSettings : Entity
{
    /// <summary>Id of the only row, so two first saves at the same time collide instead of creating two.</summary>
    public static readonly Guid SingletonId = new("b1111111-0000-4000-8000-000000000001");

    /// <summary>Overrides Billing:AutoImport:Enabled when set.</summary>
    public bool? AutoImportEnabled { get; set; }

    /// <summary>Overrides Billing:AutoImport:DayOfMonth (1–28) when set.</summary>
    public int? AutoImportDayOfMonth { get; set; }
}

/// <summary>Where an effective setting comes from.</summary>
public enum BillingSettingSource
{
    Configuration,
    Console,
}

/// <summary>
/// ADMIN-AUTOIMPORT-01: one change of a console billing setting, with its previous and new stored value (null means
/// "follows the configuration"). Append-only, like <see cref="AuditEntry"/>, which also records the update.
/// </summary>
public class BillingSettingChange
{
    public const int ValueMaxLength = 16;

    public long Id { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public Guid? ActorObjectId { get; set; }

    /// <summary>Property of <see cref="BillingSettings"/> that changed.</summary>
    public required string Setting { get; set; }

    public string? OldValue { get; set; }
    public string? NewValue { get; set; }
    public string? CorrelationId { get; set; }
}
