using CspCommerce.Api.Domain;
using CspCommerce.Api.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace CspCommerce.Api.Persistence;

public class AppDbContext(DbContextOptions<AppDbContext> options, ICurrentUser currentUser, TimeProvider clock)
    : DbContext(options)
{
    public DbSet<Organization> Organizations => Set<Organization>();
    public DbSet<OrganizationMembership> OrganizationMemberships => Set<OrganizationMembership>();
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();
    public DbSet<CustomerSubscription> CustomerSubscriptions => Set<CustomerSubscription>();
    public DbSet<PartnerCenterProduct> PartnerCenterProducts => Set<PartnerCenterProduct>();
    public DbSet<SyncRun> SyncRuns => Set<SyncRun>();
    public DbSet<ProductCategory> ProductCategories => Set<ProductCategory>();
    public DbSet<CatalogItem> CatalogItems => Set<CatalogItem>();
    public DbSet<CustomerPrice> CustomerPrices => Set<CustomerPrice>();
    public DbSet<CatalogItemAudience> CatalogItemAudiences => Set<CatalogItemAudience>();
    public DbSet<PriceListEntry> PriceListEntries => Set<PriceListEntry>();
    public DbSet<QuoteRequest> QuoteRequests => Set<QuoteRequest>();
    public DbSet<CspCommerce.Api.Operations.WorkerInstance> WorkerInstances => Set<CspCommerce.Api.Operations.WorkerInstance>();
    public DbSet<ExchangeRate> ExchangeRates => Set<ExchangeRate>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderLine> OrderLines => Set<OrderLine>();
    public DbSet<ProvisioningOperation> ProvisioningOperations => Set<ProvisioningOperation>();
    public DbSet<FeatureActivation> FeatureActivations => Set<FeatureActivation>();
    public DbSet<SubscriptionChangeLogEntry> SubscriptionChangeLog => Set<SubscriptionChangeLogEntry>();
    public DbSet<ManagedPlanEnrollment> ManagedPlanEnrollments => Set<ManagedPlanEnrollment>();
    public DbSet<PlanTagTask> PlanTagTasks => Set<PlanTagTask>();

    /// <summary>PLAN-TAGS-01: one open console item per key. Portable to SQLite and PostgreSQL.</summary>
    internal const string OpenPlanTagTaskFilter = "\"Status\" = 'Open' AND NOT \"IsDeleted\"";

    /// <summary>Live operations that block another purchase of the same line (PROV-AUTO-02). Portable to SQLite and PostgreSQL.</summary>
    /// <summary>Sync runs that block another run of the same kind and scope (SYNC-ONLINE-01). Portable to SQLite and PostgreSQL.</summary>
    internal const string ActiveSyncRunFilter = "\"Status\" IN ('Pending', 'Running') AND NOT \"IsDeleted\"";

    internal const string ActiveLiveOperationFilter =
        "\"Mode\" = 'Live' AND \"Status\" IN ('Pending', 'InProgress', 'Succeeded', 'Accepted', 'NeedsReconciliation') AND NOT \"IsDeleted\"";
    public DbSet<PartnerInvoice> PartnerInvoices => Set<PartnerInvoice>();
    public DbSet<ReconciliationLine> ReconciliationLines => Set<ReconciliationLine>();
    public DbSet<BillingImportRun> BillingImportRuns => Set<BillingImportRun>();
    public DbSet<BillingSettings> BillingSettings => Set<BillingSettings>();
    public DbSet<BillingSettingChange> BillingSettingChanges => Set<BillingSettingChange>();
    public DbSet<CustomerStatement> CustomerStatements => Set<CustomerStatement>();
    public DbSet<StatementLine> StatementLines => Set<StatementLine>();
    public DbSet<UseCase> UseCases => Set<UseCase>();
    public DbSet<UseCaseTier> UseCaseTiers => Set<UseCaseTier>();
    public DbSet<UseCaseItem> UseCaseItems => Set<UseCaseItem>();
    public DbSet<SupportConversation> SupportConversations => Set<SupportConversation>();
    public DbSet<SupportMessage> SupportMessages => Set<SupportMessage>();
    public DbSet<SupportCase> SupportCases => Set<SupportCase>();
    public DbSet<CspCommerce.Api.Notifications.OutboxMessage> OutboxMessages => Set<CspCommerce.Api.Notifications.OutboxMessage>();
    public DbSet<CspCommerce.Api.Notifications.LicenseActionNotification> LicenseActionNotifications => Set<CspCommerce.Api.Notifications.LicenseActionNotification>();
    public DbSet<GdapRelationship> GdapRelationships => Set<GdapRelationship>();
    public DbSet<GdapRead> GdapReads => Set<GdapRead>();
    public DbSet<LicenseInsightRun> LicenseInsightRuns => Set<LicenseInsightRun>();
    public DbSet<LicenseInsightUser> LicenseInsightUsers => Set<LicenseInsightUser>();
    public DbSet<LicenseInsightLicense> LicenseInsightLicenses => Set<LicenseInsightLicense>();

    /// <summary>The caller this context acts for; also stamped on PostgreSQL connections for Row-Level Security.</summary>
    internal ICurrentUser Caller => currentUser;

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) =>
        // Second isolation barrier (Diagnóstico BE-03): every connection carries the caller for the RLS policies.
        optionsBuilder.AddInterceptors(RowLevelSecurityInterceptor.Instance);

    // Read by the global query filters on every query, so isolation follows the current request's caller.
    private Guid CurrentUserId => currentUser.ObjectId ?? Guid.Empty;
    private bool CurrentUserIsPartnerStaff => currentUser.IsPartnerStaff;
    private bool CurrentUserIsHomeTenant => currentUser.IsHomeTenant;
    private Guid CurrentUserTenantId => currentUser.TenantId ?? Guid.Empty;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Organization>(b =>
        {
            b.ToTable("organizations");
            b.Property(o => o.Name).HasMaxLength(Organization.NameMaxLength).IsRequired();
            b.Property(o => o.CountryCode).HasMaxLength(2).IsFixedLength().IsRequired();
            b.Property(o => o.Status).HasConversion<string>().HasMaxLength(32);
            b.Property(o => o.ConcurrencyStamp).IsConcurrencyToken();
            b.Property(o => o.PartnerCenterTags).HasMaxLength(8000);
            b.Property(o => o.SuspensionReason).HasMaxLength(Organization.SuspensionReasonMaxLength);
            b.HasIndex(o => o.PartnerCenterTenantId).IsUnique();
            b.HasIndex(o => o.Name);
            // Tenant isolation: customers only see organizations they belong to.
            b.HasQueryFilter(o => !o.IsDeleted &&
                (CurrentUserIsPartnerStaff ||
                 (o.Memberships.Any(m => !m.IsDeleted && m.UserObjectId == CurrentUserId) &&
                  // A customer-tenant user only ever sees their own tenant's organization.
                  (CurrentUserIsHomeTenant || o.PartnerCenterTenantId == CurrentUserTenantId))));
        });

        modelBuilder.Entity<OrganizationMembership>(b =>
        {
            b.ToTable("organization_memberships");
            b.Property(m => m.Role).HasConversion<string>().HasMaxLength(32);
            b.Property(m => m.Email).HasMaxLength(OrganizationMembership.EmailMaxLength);
            b.Property(m => m.Origin).HasConversion<string>().HasMaxLength(32);
            b.Property(m => m.RevokedReason).HasMaxLength(OrganizationMembership.RevokedReasonMaxLength);
            b.Property(m => m.ConcurrencyStamp).IsConcurrencyToken();
            b.HasIndex(m => new { m.OrganizationId, m.UserObjectId }).IsUnique();
            b.HasIndex(m => m.UserObjectId);
            b.HasOne(m => m.Organization).WithMany(o => o.Memberships)
                .HasForeignKey(m => m.OrganizationId).OnDelete(DeleteBehavior.Restrict);
            b.HasQueryFilter(m => !m.IsDeleted);
        });

        modelBuilder.Entity<CustomerSubscription>(b =>
        {
            b.ToTable("customer_subscriptions");
            b.Property(x => x.PartnerCenterSubscriptionId).HasMaxLength(64);
            b.Property(x => x.OfferId).HasMaxLength(128);
            b.Property(x => x.OfferName).HasMaxLength(256);
            b.Property(x => x.FriendlyName).HasMaxLength(256);
            b.Property(x => x.ProductType).HasMaxLength(64);
            b.Property(x => x.UnitType).HasMaxLength(64);
            b.Property(x => x.Status).HasMaxLength(32);
            b.Property(x => x.BillingCycle).HasMaxLength(32);
            b.Property(x => x.TermDuration).HasMaxLength(16);
            b.Property(x => x.PartnerCenterOrderId).HasMaxLength(64);
            b.Property(x => x.ConcurrencyStamp).IsConcurrencyToken();
            b.HasIndex(x => x.PartnerCenterSubscriptionId).IsUnique();
            b.HasIndex(x => x.OrganizationId);
            // One subscription per purchased order line (SUBS-NEW-01): recording a purchase again updates it.
            b.HasIndex(x => x.SourceOrderLineId).IsUnique().HasFilter("\"SourceOrderLineId\" IS NOT NULL");
            b.HasOne(x => x.Organization).WithMany()
                .HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
            // Tenant-owned: same isolation rule as organizations, keyed by OrganizationId.
            b.HasQueryFilter(x => !x.IsDeleted &&
                (CurrentUserIsPartnerStaff ||
                 OrganizationMemberships.Any(m => m.OrganizationId == x.OrganizationId && m.UserObjectId == CurrentUserId &&
                     (CurrentUserIsHomeTenant || m.Organization!.PartnerCenterTenantId == CurrentUserTenantId))));
        });

        modelBuilder.Entity<PartnerCenterProduct>(b =>
        {
            b.ToTable("partner_center_products");
            b.Property(x => x.ProductId).HasMaxLength(64);
            b.Property(x => x.Country).HasMaxLength(2).IsFixedLength();
            b.Property(x => x.TargetView).HasMaxLength(64);
            b.Property(x => x.Title).HasMaxLength(512);
            b.Property(x => x.Description).HasMaxLength(4000);
            b.Property(x => x.ProductType).HasMaxLength(64);
            b.Property(x => x.PublisherName).HasMaxLength(256);
            b.Property(x => x.ConcurrencyStamp).IsConcurrencyToken();
            b.HasIndex(x => new { x.ProductId, x.Country, x.TargetView }).IsUnique();
            b.HasQueryFilter(x => !x.IsDeleted);
        });

        modelBuilder.Entity<SyncRun>(b =>
        {
            b.ToTable("sync_runs");
            b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(32);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(32);
            b.Property(x => x.Error).HasMaxLength(2000);
            b.Property(x => x.Trigger).HasConversion<string>().HasMaxLength(16);
            b.Property(x => x.Scope).HasMaxLength(40);
            b.Property(x => x.ScheduleKey).HasMaxLength(64);
            b.Property(x => x.ConcurrencyStamp).IsConcurrencyToken();
            b.HasIndex(x => new { x.Kind, x.Status });
            // SYNC-ONLINE-01: one active run per kind and scope, whoever starts it (console, scheduler, customer) and on
            // whichever replica; and one scheduled run per slot.
            b.HasIndex(x => new { x.Kind, x.Scope }, "IX_sync_runs_one_active_per_kind_scope").IsUnique()
                .HasFilter(ActiveSyncRunFilter);
            b.HasIndex(x => x.ScheduleKey).IsUnique();
            b.HasIndex(x => new { x.OrganizationId, x.CreatedAt });
            b.HasQueryFilter(x => !x.IsDeleted);
        });

        modelBuilder.Entity<ProductCategory>(b =>
        {
            b.ToTable("product_categories");
            b.Property(x => x.Name).HasMaxLength(100);
            b.Property(x => x.Slug).HasMaxLength(100);
            b.Property(x => x.Group).HasConversion<string>().HasMaxLength(16);
            b.Property(x => x.ConcurrencyStamp).IsConcurrencyToken();
            b.HasIndex(x => x.Slug).IsUnique();
            b.HasQueryFilter(x => !x.IsDeleted);
        });

        modelBuilder.Entity<CatalogItem>(b =>
        {
            b.ToTable("catalog_items");
            b.Property(x => x.Sku).HasMaxLength(64);
            b.Property(x => x.Name).HasMaxLength(200);
            b.Property(x => x.Description).HasMaxLength(4000);
            b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(32);
            b.Property(x => x.TermDuration).HasMaxLength(16);
            b.Property(x => x.BillingCycle).HasMaxLength(16);
            b.Property(x => x.CostUsd).HasPrecision(18, 4);
            b.Property(x => x.DefaultMarginPercent).HasPrecision(9, 4);
            b.Property(x => x.FixedListPriceUsd).HasPrecision(18, 4);
            b.Ignore(x => x.IsPartnerService);
            b.Ignore(x => x.IsPercentPriced);
            b.Ignore(x => x.EffectivePercentBase);
            b.Property(x => x.PricingModel).HasConversion<string>().HasMaxLength(24);
            b.Property(x => x.ServiceLine).HasConversion<string>().HasMaxLength(16);
            b.Property(x => x.PercentOfStatement).HasPrecision(9, 4);
            b.Property(x => x.PercentBase).HasConversion<string>().HasMaxLength(16);
            b.Property(x => x.Badge).HasMaxLength(30);
            b.Property(x => x.BelowCostJustification).HasMaxLength(500);
            b.Property(x => x.BestFor).HasMaxLength(200);
            b.Property(x => x.Highlights).HasConversion(
                v => System.Text.Json.JsonSerializer.Serialize(v, (System.Text.Json.JsonSerializerOptions?)null),
                v => System.Text.Json.JsonSerializer.Deserialize<List<string>>(v, (System.Text.Json.JsonSerializerOptions?)null) ?? new List<string>(),
                new Microsoft.EntityFrameworkCore.ChangeTracking.ValueComparer<List<string>>(
                    (a, b) => a!.SequenceEqual(b!), v => v.Aggregate(0, (h, x) => HashCode.Combine(h, x.GetHashCode())), v => v.ToList()))
                .HasMaxLength(2000);
            b.Property(x => x.PartnerCenterProductId).HasMaxLength(64);
            b.Property(x => x.PartnerCenterSkuId).HasMaxLength(64);
            b.Property(x => x.PartnerCenterAvailabilityId).HasMaxLength(64);
            b.Property(x => x.MicrosoftName).HasMaxLength(CatalogItem.MicrosoftNameMaxLength);
            b.Property(x => x.UnavailableReason).HasMaxLength(CatalogItem.UnavailableReasonMaxLength);
            b.Property(x => x.ConcurrencyStamp).IsConcurrencyToken();
            b.HasIndex(x => x.Sku).IsUnique();
            b.HasIndex(x => new { x.PartnerCenterProductId, x.PartnerCenterSkuId });
            b.HasOne(x => x.Category).WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Restrict);
            b.HasQueryFilter(x => !x.IsDeleted);
        });

        modelBuilder.Entity<CspCommerce.Api.Operations.WorkerInstance>(b =>
        {
            b.ToTable("worker_instances");
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.MachineName).HasMaxLength(128);
            b.HasIndex(x => x.HeartbeatAt);
        });

        modelBuilder.Entity<QuoteRequest>(b =>
        {
            b.ToTable("quote_requests");
            b.Property(x => x.Subject).HasMaxLength(200);
            b.Property(x => x.Details).HasMaxLength(4000);
            b.Property(x => x.Source).HasMaxLength(64);
            b.Property(x => x.RequestedByName).HasMaxLength(200);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            b.Property(x => x.ConcurrencyStamp).IsConcurrencyToken();
            b.HasIndex(x => new { x.Status, x.CreatedAt });
            b.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
            b.HasQueryFilter(x => !x.IsDeleted &&
                (CurrentUserIsPartnerStaff ||
                 OrganizationMemberships.Any(m => m.OrganizationId == x.OrganizationId && m.UserObjectId == CurrentUserId &&
                     (CurrentUserIsHomeTenant || m.Organization!.PartnerCenterTenantId == CurrentUserTenantId))));
        });

        modelBuilder.Entity<PriceListEntry>(b =>
        {
            b.ToTable("price_list_entries");
            b.Property(x => x.Market).HasMaxLength(8);
            b.Property(x => x.Currency).HasMaxLength(3);
            b.Property(x => x.ProductId).HasMaxLength(64);
            b.Property(x => x.SkuId).HasMaxLength(64);
            b.Property(x => x.ProductTitle).HasMaxLength(300);
            b.Property(x => x.SkuTitle).HasMaxLength(300);
            b.Property(x => x.TermDuration).HasMaxLength(16);
            b.Property(x => x.BillingCycle).HasMaxLength(16);
            b.Property(x => x.Segment).HasMaxLength(32);
            b.Property(x => x.UnitPrice).HasPrecision(18, 4);
            b.Property(x => x.ErpPrice).HasPrecision(18, 4);
            b.Property(x => x.ConcurrencyStamp).IsConcurrencyToken();
            b.HasIndex(x => new { x.Market, x.ProductId, x.SkuId, x.TermDuration, x.BillingCycle });
            b.HasQueryFilter(x => !x.IsDeleted);
        });

        modelBuilder.Entity<CatalogItemAudience>(b =>
        {
            b.ToTable("catalog_item_audiences");
            b.Property(x => x.ConcurrencyStamp).IsConcurrencyToken();
            b.HasIndex(x => new { x.CatalogItemId, x.OrganizationId }).IsUnique();
            b.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<CatalogItem>().WithMany().HasForeignKey(x => x.CatalogItemId).OnDelete(DeleteBehavior.Cascade);
            b.HasQueryFilter(x => !x.IsDeleted);
        });

        modelBuilder.Entity<CustomerPrice>(b =>
        {
            b.ToTable("customer_prices");
            b.Property(x => x.MarginPercent).HasPrecision(9, 4);
            b.Property(x => x.FixedUnitPriceUsd).HasPrecision(18, 4);
            b.Property(x => x.BelowCostJustification).HasMaxLength(500);
            b.Property(x => x.ConcurrencyStamp).IsConcurrencyToken();
            b.HasIndex(x => new { x.OrganizationId, x.CatalogItemId }).IsUnique();
            b.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<CatalogItem>().WithMany().HasForeignKey(x => x.CatalogItemId).OnDelete(DeleteBehavior.Restrict);
            b.HasQueryFilter(x => !x.IsDeleted &&
                (CurrentUserIsPartnerStaff ||
                 OrganizationMemberships.Any(m => m.OrganizationId == x.OrganizationId && m.UserObjectId == CurrentUserId &&
                     (CurrentUserIsHomeTenant || m.Organization!.PartnerCenterTenantId == CurrentUserTenantId))));
        });

        modelBuilder.Entity<ExchangeRate>(b =>
        {
            b.ToTable("exchange_rates");
            b.Property(x => x.FromCurrency).HasMaxLength(3).IsFixedLength();
            b.Property(x => x.ToCurrency).HasMaxLength(3).IsFixedLength();
            b.Property(x => x.Rate).HasPrecision(18, 6);
            b.Property(x => x.Source).HasMaxLength(200);
            b.Property(x => x.ConcurrencyStamp).IsConcurrencyToken();
            b.HasIndex(x => new { x.FromCurrency, x.ToCurrency, x.EffectiveDate }).IsUnique();
            b.HasQueryFilter(x => !x.IsDeleted);
        });

        modelBuilder.Entity<Order>(b =>
        {
            b.ToTable("orders");
            b.Property(x => x.Number).HasMaxLength(32);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(32);
            b.Property(x => x.RejectionReason).HasMaxLength(1000);
            b.Property(x => x.TotalUsd).HasPrecision(18, 4);
            b.Property(x => x.TotalLocal).HasPrecision(18, 2);
            b.Property(x => x.LocalCurrency).HasMaxLength(3).IsFixedLength();
            b.Property(x => x.ExchangeRateUsed).HasPrecision(18, 6);
            b.Property(x => x.PurchaseTermsVersion).HasMaxLength(32);
            b.Property(x => x.SelfServiceHoldCode).HasMaxLength(64);
            b.Property(x => x.ConcurrencyStamp).IsConcurrencyToken();
            b.HasIndex(x => x.Number).IsUnique();
            b.HasIndex(x => new { x.OrganizationId, x.Status });
            // One cart per user and organization (Diagnóstico P0-01): concurrent "get or create draft" calls converge.
            b.HasIndex(x => new { x.OrganizationId, x.CreatedBy }).IsUnique()
                .HasFilter("\"Status\" = 'Draft' AND NOT \"IsDeleted\"")
                .HasDatabaseName("IX_orders_one_draft_per_user");
            b.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
            b.HasMany(x => x.Lines).WithOne().HasForeignKey(l => l.OrderId).OnDelete(DeleteBehavior.Restrict);
            b.HasQueryFilter(x => !x.IsDeleted &&
                (CurrentUserIsPartnerStaff ||
                 OrganizationMemberships.Any(m => m.OrganizationId == x.OrganizationId && m.UserObjectId == CurrentUserId &&
                     (CurrentUserIsHomeTenant || m.Organization!.PartnerCenterTenantId == CurrentUserTenantId))));
        });

        modelBuilder.Entity<PlanTagTask>(b =>
        {
            // PLAN-TAGS-01: the partner's console items about customer plan tags. Partner staff only (EF filter and RLS).
            b.ToTable("plan_tag_tasks");
            b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(24);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            b.Property(x => x.ServiceLine).HasConversion<string>().HasMaxLength(16);
            b.Property(x => x.Tag).HasMaxLength(PlanTagTask.TagMaxLength);
            b.Property(x => x.ReplacesTag).HasMaxLength(PlanTagTask.TagMaxLength);
            b.Property(x => x.Detail).HasMaxLength(PlanTagTask.DetailMaxLength);
            b.Property(x => x.DedupKey).HasMaxLength(200);
            b.Property(x => x.ConcurrencyStamp).IsConcurrencyToken();
            b.HasIndex(x => new { x.OrganizationId, x.DedupKey }).IsUnique().HasFilter(OpenPlanTagTaskFilter);
            b.HasIndex(x => new { x.Status, x.CreatedAt });
            b.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
            b.HasQueryFilter(x => !x.IsDeleted && CurrentUserIsPartnerStaff);
        });

        modelBuilder.Entity<ManagedPlanEnrollment>(b =>
        {
            // MANAGED-02: a customer's managed-services plan per service line, with its frozen rate, start and end.
            b.ToTable("managed_plan_enrollments");
            b.Property(x => x.ServiceLine).HasConversion<string>().HasMaxLength(16);
            b.Property(x => x.PercentBase).HasConversion<string>().HasMaxLength(16);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(24);
            b.Property(x => x.Origin).HasConversion<string>().HasMaxLength(16);
            b.Property(x => x.PlanName).HasMaxLength(200);
            b.Property(x => x.Sku).HasMaxLength(64);
            b.Property(x => x.PercentOfStatement).HasPrecision(9, 4);
            b.Property(x => x.EndReason).HasMaxLength(ManagedPlanEnrollment.EndReasonMaxLength);
            b.Property(x => x.ConcurrencyStamp).IsConcurrencyToken();
            b.Ignore(x => x.HoldsLine);
            // One open plan (reserved, pending confirmation or active without an end) per organization and service line:
            // the database decides a race between two submissions or two deliveries.
            b.HasIndex(x => new { x.OrganizationId, x.ServiceLine }).IsUnique()
                .HasDatabaseName(CspCommerce.Api.Marketplace.ManagedPlanEnrollments.OpenLineIndexName)
                .HasFilter(CspCommerce.Api.Marketplace.ManagedPlanEnrollments.OpenLineFilter);
            b.HasIndex(x => x.SourceOrderLineId).IsUnique().HasFilter("\"SourceOrderLineId\" IS NOT NULL");
            b.HasIndex(x => new { x.OrganizationId, x.Status });
            b.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<CatalogItem>().WithMany().HasForeignKey(x => x.CatalogItemId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<OrderLine>().WithMany().HasForeignKey(x => x.SourceOrderLineId).OnDelete(DeleteBehavior.Restrict);
            b.HasQueryFilter(x => !x.IsDeleted &&
                (CurrentUserIsPartnerStaff ||
                 OrganizationMemberships.Any(m => m.OrganizationId == x.OrganizationId && m.UserObjectId == CurrentUserId &&
                     (CurrentUserIsHomeTenant || m.Organization!.PartnerCenterTenantId == CurrentUserTenantId))));
        });

        modelBuilder.Entity<OrderLine>(b =>
        {
            b.ToTable("order_lines");
            b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(32);
            b.Property(x => x.UnitPriceUsd).HasPrecision(18, 4);
            b.Property(x => x.LineTotalUsd).HasPrecision(18, 4);
            b.Property(x => x.ItemName).HasMaxLength(200);
            b.Property(x => x.Sku).HasMaxLength(64);
            b.Property(x => x.TermDuration).HasMaxLength(16);
            b.Property(x => x.BillingCycle).HasMaxLength(16);
            b.Property(x => x.PercentOfStatement).HasPrecision(9, 4);
            b.Property(x => x.PercentBase).HasConversion<string>().HasMaxLength(16);
            b.Property(x => x.ServiceLine).HasConversion<string>().HasMaxLength(16);
            b.Property(x => x.ConcurrencyStamp).IsConcurrencyToken();
            b.HasOne<CatalogItem>().WithMany().HasForeignKey(x => x.CatalogItemId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<CustomerSubscription>().WithMany().HasForeignKey(x => x.TargetSubscriptionId).OnDelete(DeleteBehavior.Restrict);
            // Lines are only reachable through their (tenant-filtered) order.
            b.HasQueryFilter(x => !x.IsDeleted);
        });

        modelBuilder.Entity<ProvisioningOperation>(b =>
        {
            b.ToTable("provisioning_operations");
            b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(32);
            b.Property(x => x.Mode).HasConversion<string>().HasMaxLength(16);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(32);
            b.Property(x => x.CartId).HasMaxLength(64);
            b.Property(x => x.PartnerCenterOrderId).HasMaxLength(64);
            b.Property(x => x.PartnerCenterSubscriptionId).HasMaxLength(64);
            b.Property(x => x.RequestPayload).HasMaxLength(20000);
            b.Property(x => x.Error).HasMaxLength(2000);
            b.Property(x => x.FailureCode).HasMaxLength(ProvisioningOperation.FailureCodeMaxLength);
            b.Property(x => x.PartnerCenterError).HasMaxLength(ProvisioningOperation.PartnerCenterErrorMaxLength);
            b.Property(x => x.Trigger).HasConversion<string>().HasMaxLength(16);
            b.Property(x => x.ConcurrencyStamp).IsConcurrencyToken();
            b.HasIndex(x => x.OrderId);
            b.HasIndex(x => x.SourceCheckDueAtMs);
            b.HasIndex(x => x.RequestId).IsUnique();
            // PROV-AUTO-02: at most one live operation per order line that is queued, running, done or awaiting
            // reconciliation. A second purchase of the same line (double click, double approval, two replicas) fails here.
            b.HasIndex(x => x.OrderLineId);
            b.HasIndex(x => x.OrderLineId, "IX_provisioning_operations_one_active_live_per_line").IsUnique()
                .HasFilter(ActiveLiveOperationFilter);
            b.HasOne<Order>().WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<OrderLine>().WithMany().HasForeignKey(x => x.OrderLineId).OnDelete(DeleteBehavior.Restrict);
            b.HasQueryFilter(x => !x.IsDeleted &&
                (CurrentUserIsPartnerStaff ||
                 OrganizationMemberships.Any(m => m.OrganizationId == x.OrganizationId && m.UserObjectId == CurrentUserId &&
                     (CurrentUserIsHomeTenant || m.Organization!.PartnerCenterTenantId == CurrentUserTenantId))));
        });

        modelBuilder.Entity<SubscriptionChangeLogEntry>(b =>
        {
            // SYNC-ONLINE-01: append-only change log of customers' subscriptions (insert only; a PostgreSQL trigger rejects
            // UPDATE and DELETE). Customers read only their own organization's rows, like every organization-owned table.
            b.ToTable("subscription_change_log");
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.OrganizationName).HasMaxLength(Organization.NameMaxLength);
            b.Property(x => x.ActorName).HasMaxLength(200);
            b.Property(x => x.ActorUpn).HasMaxLength(256);
            b.Property(x => x.ActorRole).HasConversion<string>().HasMaxLength(16);
            b.Property(x => x.Source).HasConversion<string>().HasMaxLength(24);
            b.Property(x => x.Action).HasConversion<string>().HasMaxLength(16);
            b.Property(x => x.Result).HasConversion<string>().HasMaxLength(16);
            b.Property(x => x.PartnerCenterSubscriptionId).HasMaxLength(128);
            b.Property(x => x.ProductName).HasMaxLength(256);
            b.Property(x => x.StatusBefore).HasMaxLength(32);
            b.Property(x => x.StatusAfter).HasMaxLength(32);
            b.Property(x => x.ResultCode).HasMaxLength(64);
            b.Property(x => x.Detail).HasMaxLength(500);
            b.Property(x => x.PartnerCenterRequestId).HasMaxLength(64);
            b.Property(x => x.OrderNumber).HasMaxLength(32);
            b.Property(x => x.CorrelationId).HasMaxLength(64);
            b.Property(x => x.IpAddress).HasMaxLength(64);
            b.Property(x => x.UserAgent).HasMaxLength(512);
            // CHANGELOG-APPLIED-01: one "Aplicado" / "No confirmado" per operation, whichever process or replica records it.
            b.Property(x => x.IdempotencyKey).HasMaxLength(80);
            b.HasIndex(x => x.IdempotencyKey).IsUnique();
            b.HasIndex(x => x.OrderId);
            b.HasIndex(x => new { x.OrganizationId, x.OccurredAtMs });
            b.HasIndex(x => x.OccurredAtMs);
            b.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
            b.HasQueryFilter(x =>
                CurrentUserIsPartnerStaff ||
                OrganizationMemberships.Any(m => m.OrganizationId == x.OrganizationId && m.UserObjectId == CurrentUserId &&
                    (CurrentUserIsHomeTenant || m.Organization!.PartnerCenterTenantId == CurrentUserTenantId)));
        });

        modelBuilder.Entity<FeatureActivation>(b =>
        {
            b.ToTable("feature_activations");
            b.HasKey(x => x.Key);
            b.Property(x => x.Key).HasMaxLength(64);
        });

        modelBuilder.Entity<PartnerInvoice>(b =>
        {
            b.ToTable("partner_invoices");
            b.Property(x => x.InvoiceNumber).HasMaxLength(32);
            b.Property(x => x.TotalCharges).HasPrecision(18, 4);
            b.Property(x => x.Currency).HasMaxLength(3);
            b.Property(x => x.InvoiceType).HasMaxLength(32);
            b.Property(x => x.IngestStatus).HasConversion<string>().HasMaxLength(16);
            b.Property(x => x.Source).HasConversion<string>().HasMaxLength(16);
            b.Property(x => x.SourceFileName).HasMaxLength(256);
            b.Property(x => x.IngestStage).HasConversion<string>().HasMaxLength(24);
            b.Property(x => x.ManifestETag).HasMaxLength(128);
            b.Property(x => x.Error).HasMaxLength(2000);
            b.Property(x => x.ConcurrencyStamp).IsConcurrencyToken();
            b.HasIndex(x => x.InvoiceNumber).IsUnique();
            b.HasQueryFilter(x => !x.IsDeleted);
        });

        modelBuilder.Entity<BillingSettings>(b =>
        {
            // ADMIN-AUTOIMPORT-01: one row (BillingSettings.SingletonId); partner-only through the Finance endpoints.
            b.ToTable("billing_settings");
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.ConcurrencyStamp).IsConcurrencyToken();
            b.HasQueryFilter(x => !x.IsDeleted);
        });

        modelBuilder.Entity<BillingSettingChange>(b =>
        {
            b.ToTable("billing_setting_changes");
            b.Property(x => x.Setting).HasMaxLength(64);
            b.Property(x => x.OldValue).HasMaxLength(BillingSettingChange.ValueMaxLength);
            b.Property(x => x.NewValue).HasMaxLength(BillingSettingChange.ValueMaxLength);
            b.Property(x => x.CorrelationId).HasMaxLength(64);
            b.HasIndex(x => x.OccurredAt);
        });

        modelBuilder.Entity<BillingImportRun>(b =>
        {
            b.ToTable("billing_import_runs");
            b.Property(x => x.Trigger).HasConversion<string>().HasMaxLength(16);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(32);
            b.Property(x => x.Period).HasMaxLength(7);
            b.Property(x => x.ScheduleKey).HasMaxLength(32);
            b.Property(x => x.Details).HasMaxLength(4000);
            b.Property(x => x.Error).HasMaxLength(2000);
            b.Property(x => x.ConcurrencyStamp).IsConcurrencyToken();
            b.HasIndex(x => x.ScheduleKey).IsUnique();
            b.HasIndex(x => new { x.Period, x.Trigger, x.Status });
            b.HasQueryFilter(x => !x.IsDeleted);
        });

        modelBuilder.Entity<ReconciliationLine>(b =>
        {
            b.ToTable("reconciliation_lines");
            b.Property(x => x.CustomerName).HasMaxLength(256);
            b.Property(x => x.OrderId).HasMaxLength(64);
            b.Property(x => x.ProductId).HasMaxLength(64);
            b.Property(x => x.SkuId).HasMaxLength(64);
            b.Property(x => x.AvailabilityId).HasMaxLength(64);
            b.Property(x => x.ProductName).HasMaxLength(256);
            b.Property(x => x.SubscriptionId).HasMaxLength(64);
            b.Property(x => x.ChargeType).HasMaxLength(64);
            b.Property(x => x.TermAndBillingCycle).HasMaxLength(128);
            b.Property(x => x.Currency).HasMaxLength(3);
            b.Property(x => x.CreditReasonCode).HasMaxLength(64);
            b.Property(x => x.ReferenceId).HasMaxLength(64);
            foreach (var amount in new[] { nameof(ReconciliationLine.UnitPrice), nameof(ReconciliationLine.EffectiveUnitPrice),
                         nameof(ReconciliationLine.Subtotal), nameof(ReconciliationLine.TaxTotal), nameof(ReconciliationLine.Total) })
            {
                b.Property(amount).HasPrecision(18, 6);
            }
            b.Property(x => x.BillableQuantity).HasPrecision(18, 6);
            b.HasIndex(x => x.PartnerInvoiceId);
            b.HasIndex(x => new { x.PartnerInvoiceId, x.OrganizationId });
            b.HasOne<PartnerInvoice>().WithMany().HasForeignKey(x => x.PartnerInvoiceId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<CustomerStatement>(b =>
        {
            b.ToTable("customer_statements");
            b.Property(x => x.Number).HasMaxLength(64);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            b.Property(x => x.Currency).HasMaxLength(3);
            b.Property(x => x.CostUsd).HasPrecision(18, 4);
            b.Property(x => x.RevenueUsd).HasPrecision(18, 4);
            b.Ignore(x => x.MarginUsd);
            b.Property(x => x.FiscalProvider).HasMaxLength(64);
            b.Property(x => x.FiscalAuthorizationNumber).HasMaxLength(64);
            b.Property(x => x.FiscalSeries).HasMaxLength(32);
            b.Property(x => x.FiscalNumber).HasMaxLength(32);
            b.Property(x => x.ConcurrencyStamp).IsConcurrencyToken();
            b.HasIndex(x => x.Number).IsUnique();
            b.HasIndex(x => new { x.PartnerInvoiceId, x.OrganizationId }).IsUnique();
            b.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<PartnerInvoice>().WithMany().HasForeignKey(x => x.PartnerInvoiceId).OnDelete(DeleteBehavior.Restrict);
            b.HasMany(x => x.Lines).WithOne().HasForeignKey(l => l.StatementId).OnDelete(DeleteBehavior.Restrict);
            b.HasQueryFilter(x => !x.IsDeleted &&
                (CurrentUserIsPartnerStaff ||
                 OrganizationMemberships.Any(m => m.OrganizationId == x.OrganizationId && m.UserObjectId == CurrentUserId &&
                     (CurrentUserIsHomeTenant || m.Organization!.PartnerCenterTenantId == CurrentUserTenantId))));
        });

        modelBuilder.Entity<StatementLine>(b =>
        {
            b.ToTable("statement_lines");
            b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16);
            b.Property(x => x.Category).HasConversion<string>().HasMaxLength(24);
            b.Property(x => x.Description).HasMaxLength(500);
            b.Property(x => x.SubscriptionId).HasMaxLength(64);
            b.Property(x => x.Quantity).HasPrecision(18, 6);
            b.Property(x => x.CostUsd).HasPrecision(18, 4);
            b.Property(x => x.RevenueUsd).HasPrecision(18, 4);
            b.Property(x => x.PricingBasis).HasMaxLength(32);
            b.Property(x => x.ConcurrencyStamp).IsConcurrencyToken();
            // Reachable only through the (tenant-filtered) statement.
            b.HasQueryFilter(x => !x.IsDeleted);
        });

        // Licensing recommendations by use case (Diagnóstico 4.4): partner-wide content, not tenant data.
        modelBuilder.Entity<UseCase>(b =>
        {
            b.ToTable("use_cases");
            b.Property(x => x.Slug).HasMaxLength(UseCase.SlugMaxLength);
            b.Property(x => x.Title).HasMaxLength(200);
            b.Property(x => x.Summary).HasMaxLength(1000);
            b.Property(x => x.Service).HasMaxLength(1000);
            b.Property(x => x.Outcomes).HasConversion(
                v => System.Text.Json.JsonSerializer.Serialize(v, (System.Text.Json.JsonSerializerOptions?)null),
                v => System.Text.Json.JsonSerializer.Deserialize<List<string>>(v, (System.Text.Json.JsonSerializerOptions?)null) ?? new List<string>(),
                new ValueComparer<List<string>>(
                    (a, b) => a!.SequenceEqual(b!), v => v.Aggregate(0, (h, x) => HashCode.Combine(h, x.GetHashCode())), v => v.ToList()))
                .HasMaxLength(4000);
            b.Property(x => x.ConcurrencyStamp).IsConcurrencyToken();
            b.HasIndex(x => x.Slug).IsUnique().HasFilter("NOT \"IsDeleted\"");
            b.HasMany(x => x.Tiers).WithOne().HasForeignKey(t => t.UseCaseId).OnDelete(DeleteBehavior.Restrict);
            b.HasQueryFilter(x => !x.IsDeleted);
        });

        modelBuilder.Entity<UseCaseTier>(b =>
        {
            b.ToTable("use_case_tiers");
            b.Property(x => x.Label).HasMaxLength(100);
            b.Property(x => x.ConcurrencyStamp).IsConcurrencyToken();
            b.HasMany(x => x.Items).WithOne().HasForeignKey(i => i.TierId).OnDelete(DeleteBehavior.Restrict);
            b.HasQueryFilter(x => !x.IsDeleted);
        });

        modelBuilder.Entity<UseCaseItem>(b =>
        {
            b.ToTable("use_case_items");
            b.Property(x => x.Role).HasConversion<string>().HasMaxLength(16);
            b.Property(x => x.LicenseName).HasMaxLength(200);
            b.Property(x => x.Why).HasMaxLength(500);
            b.Property(x => x.PartnerCenterProductId).HasMaxLength(64);
            b.Property(x => x.PartnerCenterSkuId).HasMaxLength(64);
            b.Property(x => x.ConcurrencyStamp).IsConcurrencyToken();
            b.Ignore(x => x.IsLinked);
            b.HasOne<CatalogItem>().WithMany().HasForeignKey(x => x.CatalogItemId).OnDelete(DeleteBehavior.Restrict);
            b.HasQueryFilter(x => !x.IsDeleted);
        });

        // Support (SUPPORT-01): a customer only sees their own conversations, and never the agents' internal notes.
        modelBuilder.Entity<SupportConversation>(b =>
        {
            b.ToTable("support_conversations");
            b.Property(x => x.UserName).HasMaxLength(200);
            b.Property(x => x.UserEmail).HasMaxLength(256);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            b.Property(x => x.Technology).HasConversion<string>().HasMaxLength(16);
            b.Property(x => x.ConcurrencyStamp).IsConcurrencyToken();
            b.HasIndex(x => new { x.OrganizationId, x.UserObjectId, x.Status });
            b.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
            // SUPPORT-04: the organization's customer admins also read the conversations that became a case («Mis casos»).
            b.HasQueryFilter(x => !x.IsDeleted &&
                (CurrentUserIsPartnerStaff || x.UserObjectId == CurrentUserId ||
                 (SupportCases.Any(c => c.ConversationId == x.Id) && OrganizationMemberships.Any(m => m.OrganizationId == x.OrganizationId && m.UserObjectId == CurrentUserId && m.Role == OrganizationRole.CustomerAdmin && (CurrentUserIsHomeTenant || m.Organization!.PartnerCenterTenantId == CurrentUserTenantId)))));
        });

        modelBuilder.Entity<SupportMessage>(b =>
        {
            b.ToTable("support_messages");
            b.Property(x => x.Body).HasMaxLength(SupportMessage.BodyMaxLength);
            b.Property(x => x.AuthorName).HasMaxLength(200);
            b.Property(x => x.Role).HasConversion<string>().HasMaxLength(16);
            b.Property(x => x.ConcurrencyStamp).IsConcurrencyToken();
            b.HasIndex(x => new { x.ConversationId, x.Sequence }).IsUnique();
            b.HasOne<SupportConversation>().WithMany().HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
            b.HasQueryFilter(x => !x.IsDeleted &&
                (CurrentUserIsPartnerStaff ||
                 (!x.IsInternal && SupportConversations.Any(c => c.Id == x.ConversationId &&
                     (c.UserObjectId == CurrentUserId || (SupportCases.Any(sc => sc.ConversationId == c.Id) && OrganizationMemberships.Any(m => m.OrganizationId == c.OrganizationId && m.UserObjectId == CurrentUserId && m.Role == OrganizationRole.CustomerAdmin && (CurrentUserIsHomeTenant || m.Organization!.PartnerCenterTenantId == CurrentUserTenantId))))))));
        });

        modelBuilder.Entity<SupportCase>(b =>
        {
            b.ToTable("support_cases");
            b.Property(x => x.Number).HasMaxLength(32);
            b.Property(x => x.Subject).HasMaxLength(SupportCase.SubjectMaxLength);
            b.Property(x => x.Summary).HasMaxLength(SupportCase.SummaryMaxLength);
            b.Property(x => x.Product).HasMaxLength(64);
            b.Property(x => x.Severity).HasConversion<string>().HasMaxLength(16);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            b.Property(x => x.Level).HasConversion<string>().HasMaxLength(4);
            b.Property(x => x.RequestedByName).HasMaxLength(200);
            b.Property(x => x.RequestedByEmail).HasMaxLength(256);
            b.Property(x => x.AssignedToName).HasMaxLength(200);
            b.Property(x => x.ExternalSystem).HasMaxLength(64);
            b.Property(x => x.ExternalTicketId).HasMaxLength(128);
            b.Property(x => x.ExternalTicketUrl).HasMaxLength(500);
            b.Property(x => x.ConcurrencyStamp).IsConcurrencyToken();
            b.HasIndex(x => x.Number).IsUnique();
            b.HasIndex(x => x.ConversationId).IsUnique();
            b.HasIndex(x => new { x.Status, x.Level });
            // «Mis casos» (SUPPORT-04) lists one organization's cases.
            b.HasIndex(x => new { x.OrganizationId, x.Status });
            b.HasOne<SupportConversation>().WithMany().HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
            // SUPPORT-04: whoever opened the case, and the organization's customer admins («Mis casos» of the organization).
            b.HasQueryFilter(x => !x.IsDeleted && (CurrentUserIsPartnerStaff || x.RequestedBy == CurrentUserId || OrganizationMemberships.Any(m => m.OrganizationId == x.OrganizationId && m.UserObjectId == CurrentUserId && m.Role == OrganizationRole.CustomerAdmin && (CurrentUserIsHomeTenant || m.Organization!.PartnerCenterTenantId == CurrentUserTenantId))));
        });

        modelBuilder.Entity<CspCommerce.Api.Notifications.OutboxMessage>(b =>
        {
            // Transactional outbox (Diagnóstico BE-10): only the notification worker reads it.
            b.ToTable("outbox_messages");
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Type).HasMaxLength(64);
            b.Property(x => x.Payload).HasMaxLength(8000);
            b.Property(x => x.CorrelationId).HasMaxLength(64);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            b.Property(x => x.LastError).HasMaxLength(CspCommerce.Api.Notifications.OutboxMessage.MaxErrorLength);
            b.Property(x => x.CompletedChannels).HasMaxLength(200);
            b.HasIndex(x => new { x.Status, x.NextAttemptAtMs });
        });

        // NOTIFY-EMAIL-01: one email per license action applied in Partner Center, for the customer's Global Administrators.
        // Organization-owned (query filter and Row-Level Security); unique per provisioning operation, so it is sent once.
        modelBuilder.Entity<CspCommerce.Api.Notifications.LicenseActionNotification>(b =>
        {
            b.ToTable("license_action_notifications");
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.OrderNumber).HasMaxLength(32);
            b.Property(x => x.Action).HasConversion<string>().HasMaxLength(16);
            b.Property(x => x.Trigger).HasConversion<string>().HasMaxLength(16);
            b.Property(x => x.ProductName).HasMaxLength(CspCommerce.Api.Notifications.LicenseActionNotification.TextMaxLength);
            b.Property(x => x.ActorName).HasMaxLength(200);
            b.Property(x => x.ActorUpn).HasMaxLength(CspCommerce.Api.Notifications.LicenseActionNotification.TextMaxLength);
            b.Property(x => x.ActorRole).HasConversion<string>().HasMaxLength(16);
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            b.Property(x => x.ReasonCode).HasMaxLength(64);
            b.Property(x => x.LastError).HasMaxLength(CspCommerce.Api.Notifications.LicenseActionNotification.ErrorMaxLength);
            b.HasIndex(x => x.ProvisioningOperationId).IsUnique();
            b.HasIndex(x => new { x.Status, x.NextAttemptAtMs });
            b.HasIndex(x => new { x.OrganizationId, x.OrderId });
            b.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
            b.HasQueryFilter(x =>
                CurrentUserIsPartnerStaff ||
                OrganizationMemberships.Any(m => m.OrganizationId == x.OrganizationId && m.UserObjectId == CurrentUserId &&
                    (CurrentUserIsHomeTenant || m.Organization!.PartnerCenterTenantId == CurrentUserTenantId)));
        });

        // GDAP-01: mirror of the partner's GDAP relationships (Microsoft Graph), refreshed by the daily customer sync.
        modelBuilder.Entity<GdapRelationship>(b =>
        {
            b.ToTable("gdap_relationships");
            b.Property(x => x.GraphId).HasMaxLength(GdapRelationship.GraphIdMaxLength);
            b.Property(x => x.DisplayName).HasMaxLength(GdapRelationship.DisplayNameMaxLength);
            b.Property(x => x.Status).HasMaxLength(GdapRelationship.StatusMaxLength);
            b.Property(x => x.AutoExtendDuration).HasMaxLength(GdapRelationship.DurationMaxLength);
            b.Property(x => x.ConcurrencyStamp).IsConcurrencyToken();
            b.HasIndex(x => x.GraphId).IsUnique();
            b.HasIndex(x => new { x.LastReadId, x.CustomerTenantId });
            b.HasIndex(x => x.OrganizationId);
            // A customer only sees the relationships of their own organization (same rule as subscriptions; RLS too).
            b.HasQueryFilter(x => !x.IsDeleted &&
                (CurrentUserIsPartnerStaff ||
                 OrganizationMemberships.Any(m => m.OrganizationId == x.OrganizationId && m.UserObjectId == CurrentUserId &&
                     (CurrentUserIsHomeTenant || m.Organization!.PartnerCenterTenantId == CurrentUserTenantId))));
        });

        modelBuilder.Entity<GdapRead>(b =>
        {
            b.ToTable("gdap_reads");
            b.Property(x => x.Error).HasMaxLength(2000);
            b.Property(x => x.ConcurrencyStamp).IsConcurrencyToken();
            // Times and counts only; customers need the last good read to know whether their state is current.
            b.HasQueryFilter(x => !x.IsDeleted);
        });

        // LICENSE-INSIGHT-01: license and usage insight per customer tenant (Microsoft Graph app-only). Organization-owned:
        // same isolation rule as subscriptions in the query filters, and Row-Level Security in PostgreSQL.
        modelBuilder.Entity<LicenseInsightRun>(b =>
        {
            b.ToTable("license_insight_runs");
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(32);
            b.Property(x => x.Trigger).HasConversion<string>().HasMaxLength(16);
            b.Property(x => x.Period).HasMaxLength(LicenseInsightRun.PeriodMaxLength);
            b.Property(x => x.ScheduleKey).HasMaxLength(64);
            b.Property(x => x.TenantDisplayName).HasMaxLength(LicenseInsightRun.DisplayNameMaxLength);
            b.Property(x => x.Error).HasMaxLength(LicenseInsightRun.ErrorMaxLength);
            JsonList(b.Property(x => x.ToolSummary));
            JsonList(b.Property(x => x.PlatformSummary));
            JsonList(b.Property(x => x.SegmentSummary));
            JsonList(b.Property(x => x.DepartmentSummary));
            b.Property(x => x.ConcurrencyStamp).IsConcurrencyToken();
            b.HasIndex(x => x.ScheduleKey).IsUnique();
            // One active run per organization, whoever starts it (console or scheduler) and on whichever replica.
            b.HasIndex(x => x.OrganizationId, "IX_license_insight_runs_one_active_per_org").IsUnique()
                .HasFilter(CspCommerce.Api.LicenseInsight.LicenseInsightEndpoints.ActiveRunFilter);
            b.HasIndex(x => new { x.OrganizationId, x.CreatedAt });
            b.HasIndex(x => x.Status);
            b.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
            b.HasQueryFilter(x => !x.IsDeleted &&
                (CurrentUserIsPartnerStaff ||
                 OrganizationMemberships.Any(m => m.OrganizationId == x.OrganizationId && m.UserObjectId == CurrentUserId &&
                     (CurrentUserIsHomeTenant || m.Organization!.PartnerCenterTenantId == CurrentUserTenantId))));
        });

        modelBuilder.Entity<LicenseInsightUser>(b =>
        {
            b.ToTable("license_insight_users");
            foreach (var text in new[] { nameof(LicenseInsightUser.UserPrincipalName), nameof(LicenseInsightUser.DisplayName),
                         nameof(LicenseInsightUser.Department), nameof(LicenseInsightUser.JobTitle), nameof(LicenseInsightUser.City),
                         nameof(LicenseInsightUser.Country), nameof(LicenseInsightUser.CompanyName) })
            {
                b.Property(text).HasMaxLength(LicenseInsightUser.TextMaxLength);
            }
            foreach (var list in new[] { nameof(LicenseInsightUser.Licenses), nameof(LicenseInsightUser.IncludedTools),
                         nameof(LicenseInsightUser.UnusedTools), nameof(LicenseInsightUser.IncludedWithoutUsageData) })
            {
                b.Property(list).HasMaxLength(LicenseInsightUser.ListMaxLength);
            }
            b.Property(x => x.Segment).HasConversion<string>().HasMaxLength(32);
            b.HasIndex(x => x.RunId);
            b.HasIndex(x => new { x.OrganizationId, x.RunId });
            b.HasOne<LicenseInsightRun>().WithMany().HasForeignKey(x => x.RunId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
            b.HasQueryFilter(x =>
                CurrentUserIsPartnerStaff ||
                OrganizationMemberships.Any(m => m.OrganizationId == x.OrganizationId && m.UserObjectId == CurrentUserId &&
                    (CurrentUserIsHomeTenant || m.Organization!.PartnerCenterTenantId == CurrentUserTenantId)));
        });

        modelBuilder.Entity<LicenseInsightLicense>(b =>
        {
            b.ToTable("license_insight_licenses");
            b.Property(x => x.SkuPartNumber).HasMaxLength(LicenseInsightLicense.TextMaxLength);
            b.Property(x => x.DisplayName).HasMaxLength(LicenseInsightLicense.TextMaxLength);
            b.Property(x => x.CapabilityStatus).HasMaxLength(32);
            b.Property(x => x.IncludedTools).HasMaxLength(LicenseInsightUser.ListMaxLength);
            b.HasIndex(x => new { x.RunId, x.SkuId }).IsUnique();
            b.HasIndex(x => x.OrganizationId);
            b.HasOne<LicenseInsightRun>().WithMany().HasForeignKey(x => x.RunId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
            b.HasQueryFilter(x =>
                CurrentUserIsPartnerStaff ||
                OrganizationMemberships.Any(m => m.OrganizationId == x.OrganizationId && m.UserObjectId == CurrentUserId &&
                    (CurrentUserIsHomeTenant || m.Organization!.PartnerCenterTenantId == CurrentUserTenantId)));
        });

        modelBuilder.Entity<AuditEntry>(b =>
        {
            b.ToTable("audit_entries");
            b.Property(a => a.Action).HasMaxLength(32);
            b.Property(a => a.EntityType).HasMaxLength(128);
            b.Property(a => a.ChangedProperties).HasMaxLength(2000);
            b.Property(a => a.CorrelationId).HasMaxLength(64);
            b.Property(a => a.Reason).HasMaxLength(AuditEntry.ReasonMaxLength);
            b.HasIndex(a => new { a.EntityType, a.EntityId });
            b.HasIndex(a => a.OccurredAt);
        });
    }

    /// <summary>LICENSE-INSIGHT-01: summaries stored as JSON text (enums as strings), compared by their JSON.</summary>
    private static readonly System.Text.Json.JsonSerializerOptions SummaryJson = new(System.Text.Json.JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    private static void JsonList<T>(Microsoft.EntityFrameworkCore.Metadata.Builders.PropertyBuilder<List<T>> property) =>
        property.HasConversion(
            v => System.Text.Json.JsonSerializer.Serialize(v, SummaryJson),
            v => System.Text.Json.JsonSerializer.Deserialize<List<T>>(v, SummaryJson) ?? new List<T>(),
            new ValueComparer<List<T>>(
                (a, b) => System.Text.Json.JsonSerializer.Serialize(a, SummaryJson) == System.Text.Json.JsonSerializer.Serialize(b, SummaryJson),
                v => System.Text.Json.JsonSerializer.Serialize(v, SummaryJson).GetHashCode(),
                v => System.Text.Json.JsonSerializer.Deserialize<List<T>>(System.Text.Json.JsonSerializer.Serialize(v, SummaryJson), SummaryJson)!));

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        ApplyAuditRules();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        ApplyAuditRules();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    private void ApplyAuditRules()
    {
        var now = clock.GetUtcNow();
        var actor = currentUser.ObjectId;
        var audits = new List<AuditEntry>();

        // Domain events go to the outbox in this same transaction (Diagnóstico BE-10): no change without its notification.
        foreach (var evt in CspCommerce.Api.Notifications.NotificationEventTypes.FromChanges(ChangeTracker))
        {
            OutboxMessages.Add(CspCommerce.Api.Notifications.OutboxMessage.For(evt, now, currentUser.CorrelationId));
        }

        foreach (var entry in ChangeTracker.Entries<Entity>().ToList())
        {
            string action;
            switch (entry.State)
            {
                case EntityState.Added:
                    entry.Entity.CreatedAt = now;
                    entry.Entity.CreatedBy = actor;
                    action = "Created";
                    break;
                case EntityState.Deleted:
                    // Soft delete: keep the row for audit and reconciliation.
                    entry.State = EntityState.Modified;
                    entry.Entity.IsDeleted = true;
                    entry.Entity.DeletedAt = now;
                    entry.Entity.DeletedBy = actor;
                    Touch(entry, now, actor);
                    action = "Deleted";
                    break;
                case EntityState.Modified:
                    // SYNC-ONLINE-01: a sync that only refreshes "last synced" (every few minutes, every row) changes no
                    // business data: it is saved without a new concurrency stamp or an audit entry.
                    if (OnlySyncBookkeeping(entry))
                    {
                        continue;
                    }
                    Touch(entry, now, actor);
                    action = "Updated";
                    break;
                default:
                    continue;
            }

            audits.Add(new AuditEntry
            {
                OccurredAt = now,
                ActorObjectId = actor,
                Action = action,
                EntityType = entry.Metadata.ClrType.Name,
                EntityId = entry.Entity.Id,
                ChangedProperties = action == "Updated" ? ChangedPropertyNames(entry) : null,
                CorrelationId = currentUser.CorrelationId,
            });
        }

        AuditEntries.AddRange(audits);
    }

    private static void Touch(EntityEntry<Entity> entry, DateTimeOffset now, Guid? actor)
    {
        entry.Entity.UpdatedAt = now;
        entry.Entity.UpdatedBy = actor;
        entry.Entity.ConcurrencyStamp = Guid.NewGuid();
    }

    private static readonly string[] SyncBookkeeping =
        [nameof(CustomerSubscription.LastSyncedAt), nameof(GdapRelationship.LastReadId), nameof(OrganizationMembership.LastSignInAt)];

    // ACCESS-AUTO-01: refreshing a member's "last session" alone is bookkeeping too.
    private static bool OnlySyncBookkeeping(EntityEntry<Entity> entry) =>
        entry.Entity is CustomerSubscription or PartnerCenterProduct or GdapRelationship or OrganizationMembership &&
        entry.Properties.Where(p => p.IsModified).All(p => SyncBookkeeping.Contains(p.Metadata.Name));

    private static string ChangedPropertyNames(EntityEntry<Entity> entry)
    {
        string[] bookkeeping = [nameof(Entity.ConcurrencyStamp), nameof(Entity.UpdatedAt), nameof(Entity.UpdatedBy)];
        return string.Join(',', entry.Properties
            .Where(p => p.IsModified && !bookkeeping.Contains(p.Metadata.Name))
            .Select(p => p.Metadata.Name));
    }
}
