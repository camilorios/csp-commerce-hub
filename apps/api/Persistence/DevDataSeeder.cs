using CspCommerce.Api.Domain;
using CspCommerce.Api.Marketplace;
using CspCommerce.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Persistence;

/// <summary>
/// Demo data for local development (Diagnóstico 8): a partner catalog, a demo customer organization with the
/// simulated users of <see cref="DevUsers"/> and two subscriptions (one inside and one outside the NCE cancellation
/// window). Runs only in the Development environment with <c>Database:SeedDevData=true</c>; it is idempotent (fixed IDs)
/// and never touches Partner Center. All names, tenants and e-mail addresses are fictitious.
/// </summary>
public static class DevDataSeeder
{
    public static readonly Guid DemoOrganizationId = Guid.Parse("de000000-0000-4000-8000-0000000000a1");
    public static readonly Guid OtherOrganizationId = Guid.Parse("de000000-0000-4000-8000-0000000000a2");
    public static readonly Guid OpenWindowSubscriptionId = Guid.Parse("de000000-0000-4000-8000-0000000000c1");
    public static readonly Guid ClosedWindowSubscriptionId = Guid.Parse("de000000-0000-4000-8000-0000000000c2");

    /// <summary>Bought through the portal an hour ago and not yet listed by Microsoft (SUBS-NEW-01).</summary>
    public static readonly Guid RecentPurchaseSubscriptionId = Guid.Parse("de000000-0000-4000-8000-0000000000c3");
    public static readonly Guid RecentPurchaseOrderId = Guid.Parse("de000000-0000-4000-8000-0000000000d1");

    // Fictitious Partner Center identifiers so subscriptions map to catalog items (offer "{product}:{sku}:{availability}").
    private const string BasicProduct = "DEVPROD0001";
    private const string StandardProduct = "DEVPROD0002";
    private const string PremiumProduct = "DEVPROD0003";
    private const string DefaultSku = "0001";

    public static async Task SeedDevelopmentDataIfConfiguredAsync(this WebApplication app)
    {
        // Development only: a misconfigured staging or production app never gets demo users or prices.
        if (!app.Configuration.GetValue<bool>("Database:SeedDevData") || !app.Environment.IsDevelopment())
        {
            return;
        }
        await using var scope = app.Services.CreateAsyncScope();
        var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<AppDbContext>>();
        var clock = scope.ServiceProvider.GetRequiredService<TimeProvider>();
        await using var db = new AppDbContext(options, new SystemActor("dev-seed"), clock);
        var created = await SeedAsync(db, clock.GetUtcNow());
        app.Logger.LogInformation("Development seed: {Created}", created ? "demo data created" : "already present");
    }

    /// <summary>Creates the demo data unless it already exists. Returns false when nothing had to be created.</summary>
    public static async Task<bool> SeedAsync(AppDbContext db, DateTimeOffset now, CancellationToken ct = default)
    {
        if (await db.Organizations.IgnoreQueryFilters().AnyAsync(o => o.Id == DemoOrganizationId, ct))
        {
            return false;
        }

        var business = new ProductCategory { Name = "Business", Slug = "business", SortOrder = 10 };
        var enterprise = new ProductCategory { Name = "Enterprise", Slug = "enterprise", SortOrder = 20 };
        var security = new ProductCategory { Name = "Seguridad", Slug = "addon-security", SortOrder = 50, Group = CategoryGroup.AddOn };
        var ai = new ProductCategory { Name = "IA y analítica", Slug = "addon-ai", SortOrder = 60, Group = CategoryGroup.AddOn };
        // MANAGED-01: same category as the console's managed-services template.
        var services = new ProductCategory { Name = "Servicios administrados", Slug = "servicios-administrados", SortOrder = 90, Group = CategoryGroup.Plan };
        foreach (var category in new[] { business, enterprise, security, ai, services })
        {
            // Keep categories an administrator already created with the same slug.
            var existing = await db.ProductCategories.FirstOrDefaultAsync(c => c.Slug == category.Slug, ct);
            if (existing is null)
            {
                db.ProductCategories.Add(category);
            }
            else
            {
                category.Id = existing.Id;
            }
        }

        CatalogItem License(string sku, string name, ProductCategory category, string product, string term, string cycle, decimal cost,
            string? badge = null, string? bestFor = null, string[]? highlights = null, bool featured = false) => new()
            {
                Sku = sku,
                Name = name,
                Description = $"{name} para empresas.",
                CategoryId = category.Id,
                Kind = CatalogItemKind.Microsoft365License,
                TermDuration = term,
                BillingCycle = cycle,
                CostUsd = cost,
                DefaultMarginPercent = 15,
                MaxQuantity = 300,
                IsPublished = true,
                Badge = badge,
                BestFor = bestFor,
                Highlights = [.. highlights ?? []],
                IsFeatured = featured,
                PartnerCenterProductId = product,
                PartnerCenterSkuId = DefaultSku,
                PartnerCenterAvailabilityId = $"{product}-{term}-{cycle}",
            };

        var basicMonthly = License("DEV-M365-BASIC-P1M", "Microsoft 365 Business Basic", business, BasicProduct, "P1M", BillingCycles.Monthly, 6.00m,
            bestFor: "Correo y Teams para equipos pequeños", highlights: ["Exchange 50 GB", "Teams", "OneDrive 1 TB"]);
        var basicAnnual = License("DEV-M365-BASIC-P1Y", "Microsoft 365 Business Basic", business, BasicProduct, "P1Y", BillingCycles.Annual, 60.00m,
            highlights: ["Exchange 50 GB", "Teams", "OneDrive 1 TB"]);
        var standardMonthly = License("DEV-M365-STANDARD-P1M", "Microsoft 365 Business Standard", business, StandardProduct, "P1M", BillingCycles.Monthly, 12.50m,
            badge: "Más vendido", bestFor: "Apps de Office de escritorio y colaboración", highlights: ["Apps de Office", "Teams", "Webinars"], featured: true);
        var standardAnnual = License("DEV-M365-STANDARD-P1Y", "Microsoft 365 Business Standard", business, StandardProduct, "P1Y", BillingCycles.Annual, 125.00m,
            highlights: ["Apps de Office", "Teams", "Webinars"]);
        var premiumAnnual = License("DEV-M365-PREMIUM-P1Y", "Microsoft 365 Business Premium", business, PremiumProduct, "P1Y", BillingCycles.Annual, 220.00m,
            bestFor: "Seguridad avanzada y gestión de dispositivos", highlights: ["Intune", "Defender for Business", "Entra ID P1"], featured: true);
        var e3Annual = License("DEV-M365-E3-P1Y", "Microsoft 365 E3", enterprise, "DEVPROD0004", "P1Y", BillingCycles.Annual, 432.00m,
            bestFor: "Más de 300 usuarios", highlights: ["Apps de Office", "Intune", "Cumplimiento"]);
        var defender = License("DEV-DEFENDER-P1Y", "Microsoft Defender for Office 365 (Plan 1)", security, "DEVPROD0005", "P1Y", BillingCycles.Annual, 24.00m,
            highlights: ["Protección contra phishing", "Safe Links"]);
        var copilot = License("DEV-COPILOT-P1Y", "Microsoft 365 Copilot", ai, "DEVPROD0006", "P1Y", BillingCycles.Annual, 360.00m,
            badge: "Nuevo", highlights: ["Copilot en Word, Excel y Teams"]);
        // MANAGED-01: Business 10 %, Enterprise 15 % and VIP 25 % of the monthly statement, for Microsoft 365 and for Azure.
        var managed = ManagedServicePlans.Templates.Select(t => new CatalogItem
        {
            Sku = t.Sku,
            Name = t.Name,
            CategoryId = services.Id,
            Kind = CatalogItemKind.ManagedService,
            BillingCycle = BillingCycles.Monthly,
            MinQuantity = 1,
            MaxQuantity = 1,
            IsPublished = true,
            PricingModel = CatalogPricingModel.PercentOfStatement,
            ServiceLine = t.ServiceLine,
            PercentOfStatement = t.Percent,
            BestFor = t.BestFor,
            Badge = t.Badge,
            Highlights = [.. t.Highlights],
        }).ToList();
        var unpublished = License("DEV-M365-F3-P1Y", "Microsoft 365 F3 (borrador)", enterprise, "DEVPROD0007", "P1Y", BillingCycles.Annual, 90.00m);
        unpublished.IsPublished = false;
        db.CatalogItems.AddRange(basicMonthly, basicAnnual, standardMonthly, standardAnnual, premiumAnnual, e3Annual, defender, copilot, unpublished);
        db.CatalogItems.AddRange(managed);

        var demo = new Organization
        {
            Id = DemoOrganizationId,
            Name = "Contoso Demo S.A.",
            CountryCode = "GT",
            PartnerCenterTenantId = DevUsers.CustomerTenantId,
            Memberships =
            [
                new OrganizationMembership { UserObjectId = DevUsers.CustomerAdmin.ObjectId, Role = OrganizationRole.CustomerAdmin },
                new OrganizationMembership { UserObjectId = DevUsers.CustomerUser.ObjectId, Role = OrganizationRole.CustomerUser },
            ],
        };
        // A second customer with no dev users, to see tenant isolation from the customer side.
        var other = new Organization { Id = OtherOrganizationId, Name = "Fabrikam Demo Ltda.", CountryCode = "CO" };
        db.Organizations.AddRange(demo, other);

        // Mirrors of Partner Center subscriptions (normally written by the sync): one still reducible, one past its window.
        db.CustomerSubscriptions.AddRange(
            new CustomerSubscription
            {
                Id = OpenWindowSubscriptionId,
                OrganizationId = demo.Id,
                PartnerCenterSubscriptionId = "dev-sub-0001",
                OfferId = $"{BasicProduct}:{DefaultSku}:{basicMonthly.PartnerCenterAvailabilityId}",
                OfferName = "Microsoft 365 Business Basic",
                FriendlyName = "Microsoft 365 Business Basic",
                ProductType = "OnlineServicesNCE",
                Quantity = 10,
                UnitType = "Licenses",
                Status = "active",
                BillingCycle = BillingCycles.Monthly,
                TermDuration = "P1M",
                AutoRenewEnabled = true,
                EffectiveStartDate = now.AddDays(-2),
                CommitmentEndDate = now.AddDays(28),
                CancellationAllowedUntilDate = now.AddDays(5),
                LastSyncedAt = now,
            },
            new CustomerSubscription
            {
                Id = ClosedWindowSubscriptionId,
                OrganizationId = demo.Id,
                PartnerCenterSubscriptionId = "dev-sub-0002",
                OfferId = $"{StandardProduct}:{DefaultSku}:{standardAnnual.PartnerCenterAvailabilityId}",
                OfferName = "Microsoft 365 Business Standard",
                FriendlyName = "Microsoft 365 Business Standard",
                ProductType = "OnlineServicesNCE",
                Quantity = 25,
                UnitType = "Licenses",
                Status = "active",
                BillingCycle = BillingCycles.Annual,
                TermDuration = "P1Y",
                AutoRenewEnabled = true,
                EffectiveStartDate = now.AddDays(-120),
                CommitmentEndDate = now.AddDays(245),
                CancellationAllowedUntilDate = now.AddDays(-113),
                LastSyncedAt = now,
            });

        // A purchase made through the portal an hour ago: provisioned, recorded from the order data and still waiting for
        // Microsoft's listing (SUBS-NEW-01), inside its 7-day cancellation window.
        var purchasedAt = now.AddHours(-1);
        var recentLine = new OrderLine
        {
            Kind = OrderLineKind.NewSubscription,
            CatalogItemId = premiumAnnual.Id,
            Quantity = 5,
            UnitPriceUsd = 253.00m,
            LineTotalUsd = 1265.00m,
        };
        recentLine.SnapshotItem(premiumAnnual);
        var recentOrder = new Order
        {
            Id = RecentPurchaseOrderId,
            OrganizationId = demo.Id,
            Number = $"ORD-{purchasedAt:yyyyMMdd}-DE0000D1",
            Status = OrderStatus.Provisioned,
            Lines = [recentLine],
            TotalUsd = recentLine.LineTotalUsd,
            SubmittedAt = purchasedAt.AddMinutes(-30),
            SubmittedBy = DevUsers.CustomerAdmin.ObjectId,
            CustomerApprovedAt = purchasedAt.AddMinutes(-30),
            CustomerApprovedBy = DevUsers.CustomerAdmin.ObjectId,
            PurchaseTermsAcceptedAt = purchasedAt.AddMinutes(-30),
            PurchaseTermsAcceptedBy = DevUsers.CustomerAdmin.ObjectId,
            PurchaseTermsVersion = PurchaseTerms.Version,
        };
        db.Orders.Add(recentOrder);
        db.CustomerSubscriptions.Add(new CustomerSubscription
        {
            Id = RecentPurchaseSubscriptionId,
            OrganizationId = demo.Id,
            PartnerCenterSubscriptionId = "dev-sub-0003",
            OfferId = $"{PremiumProduct}:{DefaultSku}:{premiumAnnual.PartnerCenterAvailabilityId}",
            OfferName = premiumAnnual.Name,
            FriendlyName = premiumAnnual.Name,
            ProductType = "OnlineServicesNCE",
            Quantity = 5,
            UnitType = "Licenses",
            Status = "active",
            BillingCycle = BillingCycles.Annual,
            TermDuration = "P1Y",
            AutoRenewEnabled = true,
            EffectiveStartDate = purchasedAt,
            CommitmentEndDate = purchasedAt.AddYears(1),
            CancellationAllowedUntilDate = purchasedAt.Add(CustomerSubscription.NceCancellationWindow),
            LastSyncedAt = purchasedAt,
            SourceOrderId = recentOrder.Id,
            SourceOrderLineId = recentLine.Id,
            PartnerCenterOrderId = "dev-pc-order-0003",
            PurchasedAt = purchasedAt,
            PendingSourceSince = purchasedAt,
        });

        await db.SaveChangesAsync(ct);
        return true;
    }
}
