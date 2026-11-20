using System.Net;
using System.Net.Http.Json;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Marketplace;
using CspCommerce.Api.Organizations;
using CspCommerce.Api.PartnerCenter;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CspCommerce.Api.Tests;

/// <summary>
/// CATALOG-SYNC-02: new drafts only for the term/billing-cycle combinations the partner sells
/// (PartnerCenter:CatalogDraftTermCycles, by default P1Y/monthly and P1M/monthly); existing items keep syncing; untouched
/// drafts the sync created for a combination no longer allowed are removed (soft delete, audited) and nothing published,
/// edited or referenced is ever touched.
/// </summary>
public sealed class CatalogSyncDraftTermsTests
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;
    private const string Basic = "CFQ7TTC0LH18";

    private static PcAvailability Availability(string id, params (string Term, string Cycle)[] terms) =>
        new(id, $"{Basic}:0001:{id}", true, terms.Select(t => new PcTerm(t.Term, t.Cycle, null)).ToList());

    private static readonly (string, string)[] AllThree = [("P1Y", "annual"), ("P1Y", "monthly"), ("P1M", "monthly")];

    private static async Task<SyncRunDto> RunAsync(ApiFactory factory)
    {
        var client = factory.CreateClientAs(TestUser.Operator());
        var start = await client.PostAsync("/api/v1/partner-center/sync/catalog", null);
        Assert.Equal(HttpStatusCode.Accepted, start.StatusCode);
        var run = (await start.Content.ReadFromJsonAsync<SyncRunDto>(Json))!;
        for (var i = 0; i < 300; i++)
        {
            run = (await client.GetFromJsonAsync<SyncRunDto>($"/api/v1/partner-center/sync/runs/{run.Id}", Json))!;
            if (run.Status is not (SyncStatus.Pending or SyncStatus.Running))
            {
                return run;
            }
            await Task.Delay(50);
        }
        throw new TimeoutException("Catalog sync did not finish.");
    }

    /// <summary>
    /// Partner Center's SKUs of the product, plus SKU 0099 (P1M/monthly) of the published item every test seeds first, which
    /// puts the product in the sync.
    /// </summary>
    private static void OfferSkus(ApiFactory factory, params (string Sku, (string, string)[] Terms)[] skus)
    {
        skus = [.. skus, ("0099", [("P1M", "monthly")])];
        factory.PartnerCenter.Skus[Basic] = skus.Select(s => new PcSku(s.Sku, $"Business Basic {s.Sku}", 1, 300, false, null)).ToList();
        foreach (var (sku, terms) in skus)
        {
            factory.PartnerCenter.Availabilities[$"{Basic}/{sku}"] = [Availability($"AV{sku}", terms)];
        }
    }

    private static Task<List<CatalogItem>> AllItemsAsync(ApiFactory factory) =>
        factory.WithDbAsync(db => db.CatalogItems.IgnoreQueryFilters().AsNoTracking().Where(i => i.PartnerCenterSkuId != "0099").ToListAsync());

    /// <summary>The partner's published item of the product (SKU 0099, P1M/monthly), already in line with Partner Center.</summary>
    private static Task<Guid> SeedPublishedAsync(ApiFactory factory) =>
        factory.WithDbAsync(async db =>
        {
            var item = new CatalogItem
            {
                Sku = "BB-PUBLISHED",
                Name = "Business Basic 0099",
                MicrosoftName = "Business Basic 0099",
                Category = new ProductCategory { Name = "Business", Slug = "business" },
                Kind = CatalogItemKind.Microsoft365License,
                TermDuration = "P1M",
                BillingCycle = "monthly",
                CostUsd = 6m,
                DefaultMarginPercent = 25m,
                IsPublished = true,
                PartnerCenterProductId = Basic,
                PartnerCenterSkuId = "0099",
                PartnerCenterAvailabilityId = "AV0099",
            };
            db.CatalogItems.Add(item);
            await db.SaveChangesAsync();
            return item.Id;
        });

    /// <summary>A person editing the catalog (their object ID is in the audit trail).</summary>
    private sealed record Partner(Guid? ObjectId) : ICurrentUser
    {
        public bool IsPartnerStaff => true;
        public Guid? TenantId => Guid.Parse(TestUser.HomeTenantId);
        public bool IsHomeTenant => true;
        public string? CorrelationId => null;
    }

    private static async Task<T> AsAsync<T>(ApiFactory factory, ICurrentUser actor, Func<AppDbContext, Task<T>> action)
    {
        using var scope = factory.Services.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<AppDbContext>>();
        await using var db = new AppDbContext(options, actor, TimeProvider.System);
        return await action(db);
    }

    /// <summary>A finished catalog sync run, as CATALOG-SYNC-01 left them in dev.</summary>
    private static Task<Guid> SeedCatalogRunAsync(ApiFactory factory) =>
        factory.WithDbAsync(async db =>
        {
            var run = new SyncRun { Kind = SyncKind.Catalog, Status = SyncStatus.Succeeded, Trigger = SyncTrigger.Scheduled };
            db.SyncRuns.Add(run);
            await db.SaveChangesAsync();
            return run.Id;
        });

    /// <summary>A draft exactly as the catalog sync creates it: by the system actor inside a catalog run (its correlation ID).</summary>
    private static Task<Guid> SeedSyncDraftAsync(ApiFactory factory, Guid runId, string sku, string term, string cycle) =>
        AsAsync(factory, new SystemActor(runId.ToString()), async db =>
        {
            var category = await db.ProductCategories.FirstOrDefaultAsync(c => c.Slug == CatalogSyncService.UnclassifiedSlug)
                ?? new ProductCategory { Name = "Por clasificar", Slug = CatalogSyncService.UnclassifiedSlug, SortOrder = 999 };
            var item = new CatalogItem
            {
                Sku = $"MS-{Basic}-{sku}-{term}-{cycle[0]}".ToUpperInvariant(),
                Name = $"Business Basic {sku}",
                MicrosoftName = $"Business Basic {sku}",
                Category = category,
                Kind = CatalogItemKind.Microsoft365License,
                TermDuration = term,
                BillingCycle = cycle,
                DefaultMarginPercent = 0m,
                IsPublished = false,
                PartnerCenterProductId = Basic,
                PartnerCenterSkuId = sku,
                PartnerCenterAvailabilityId = $"AV{sku}",
            };
            db.CatalogItems.Add(item);
            await db.SaveChangesAsync();
            return item.Id;
        });

    [Fact]
    public async Task DefaultConfiguration_CreatesOnlyAnnualAndMonthlyTermsBilledMonthly_AndSkipsAnnualBilling()
    {
        using var factory = new ApiFactory();
        await SeedPublishedAsync(factory);
        OfferSkus(factory, ("0001", AllThree));

        var run = await RunAsync(factory);
        var drafts = await AllItemsAsync(factory);
        var status = await factory.CreateClientAs(TestUser.Finance()).GetFromJsonAsync<CatalogSyncStatusDto>("/api/v1/marketplace/admin/catalog-sync", Json);

        Assert.Equal(SyncStatus.Succeeded, run.Status);
        Assert.Equal((2, 1, 0), (run.ItemsCreated, run.ItemsSkipped, run.ItemsCleaned));
        Assert.Equal(["P1M/monthly", "P1Y/monthly"], drafts.Select(d => $"{d.TermDuration}/{d.BillingCycle}").Order());
        Assert.Equal([$"MS-{Basic}-0001-P1M-M", $"MS-{Basic}-0001-P1Y-M"], drafts.Select(d => d.Sku).Order());
        Assert.DoesNotContain(drafts, d => d.BillingCycle == "annual");
        Assert.Equal(["P1Y/monthly", "P1M/monthly"], status!.AllowedDraftTermCycles!);
        Assert.Equal((1, 0), (status.LastRun!.ItemsSkipped, status.LastRun.ItemsCleaned));
        Assert.Empty(factory.PartnerCenter.Writes);
    }

    [Fact]
    public async Task CommaSeparatedSetting_IsRespected()
    {
        using var factory = new ApiFactory { Settings = { ["PartnerCenter:CatalogDraftTermCycles"] = " p1y/ANNUAL , P1M/monthly" } };
        await SeedPublishedAsync(factory);
        OfferSkus(factory, ("0001", AllThree));

        var run = await RunAsync(factory);
        var drafts = await AllItemsAsync(factory);

        Assert.Equal((2, 1), (run.ItemsCreated, run.ItemsSkipped));
        Assert.Equal(["P1M/monthly", "P1Y/annual"], drafts.Select(d => $"{d.TermDuration}/{d.BillingCycle}").Order());
    }

    [Fact]
    public async Task IndexedSetting_IsRespected()
    {
        using var factory = new ApiFactory { Settings = { ["PartnerCenter:CatalogDraftTermCycles:0"] = "P1Y/annual" } };
        await SeedPublishedAsync(factory);
        OfferSkus(factory, ("0001", AllThree));

        var run = await RunAsync(factory);
        var status = await factory.CreateClientAs(TestUser.Finance()).GetFromJsonAsync<CatalogSyncStatusDto>("/api/v1/marketplace/admin/catalog-sync", Json);

        Assert.Equal((1, 2), (run.ItemsCreated, run.ItemsSkipped));
        Assert.Equal("P1Y/annual", (await AllItemsAsync(factory)).Single() is var d ? $"{d.TermDuration}/{d.BillingCycle}" : null);
        Assert.Equal(["P1Y/annual"], status!.AllowedDraftTermCycles!);
    }

    [Fact]
    public void Setting_EmptyMeansTheDefault_AndInvalidCombinationsAreRejected()
    {
        Assert.Equal(["P1Y/monthly", "P1M/monthly"], CatalogDraftTerms.Parse(null)!);
        Assert.Equal(["P1Y/monthly", "P1M/monthly"], CatalogDraftTerms.Parse([""])!);
        Assert.Equal(["P1Y/monthly", "P1M/monthly"], CatalogDraftTerms.Parse([" , "])!);
        Assert.Equal(["P1M/monthly", "P1Y/monthly"], CatalogDraftTerms.Parse(["P1M/monthly", "p1y/Monthly,P1M/MONTHLY"])!);
        Assert.Null(CatalogDraftTerms.Parse(["P1M/annual"]));
        Assert.Null(CatalogDraftTerms.Parse(["P1Y"]));
        Assert.Null(CatalogDraftTerms.Parse(["P1Y/monthly,yearly"]));
    }

    [Fact]
    public void InvalidSetting_StopsTheApiFromStarting()
    {
        using var factory = new ApiFactory { Settings = { ["PartnerCenter:CatalogDraftTermCycles"] = "P1M/annual" } };

        var error = Assert.ThrowsAny<Exception>(() => factory.CreateClient());
        Assert.Contains("CatalogDraftTermCycles", error.ToString());
    }

    [Fact]
    public async Task SyncDraftsOfCombinationsNoLongerAllowed_AreRemoved_AndNothingPublishedEditedOrReferencedIsTouched()
    {
        using var factory = new ApiFactory();
        await SeedPublishedAsync(factory);
        var legacyRun = await SeedCatalogRunAsync(factory);
        // As CATALOG-SYNC-01 left them: drafts of every term and cycle, created by the sync.
        var untouchedAnnual = await SeedSyncDraftAsync(factory, legacyRun, "0001", "P1Y", "annual");
        var publishedAnnual = await SeedSyncDraftAsync(factory, legacyRun, "0002", "P1Y", "annual");
        var editedAnnual = await SeedSyncDraftAsync(factory, legacyRun, "0003", "P1Y", "annual");
        var pricedAnnual = await SeedSyncDraftAsync(factory, legacyRun, "0004", "P1Y", "annual");
        var orderedAnnual = await SeedSyncDraftAsync(factory, legacyRun, "0005", "P1Y", "annual");
        var allowedMonthly = await SeedSyncDraftAsync(factory, legacyRun, "0006", "P1Y", "monthly");
        var partner = new Partner(Guid.NewGuid());
        // The partner published one, renamed another (the trail shows a person), set a customer price on a third.
        await AsAsync(factory, partner, async db =>
        {
            var p = await db.CatalogItems.SingleAsync(i => i.Id == publishedAnnual);
            p.IsPublished = true;
            var e = await db.CatalogItems.SingleAsync(i => i.Id == editedAnnual);
            e.Description = "Revisado por el partner";
            return await db.SaveChangesAsync();
        });
        // Then the sync touched the edited one again (its UpdatedBy is the system actor once more): the trail still protects it.
        await AsAsync(factory, new SystemActor(legacyRun.ToString()), async db =>
        {
            (await db.CatalogItems.SingleAsync(i => i.Id == editedAnnual)).CostUsd = 9m;
            return await db.SaveChangesAsync();
        });
        var org = await factory.SeedOrganizationAsync("Cat02 " + Guid.NewGuid(), (Guid.NewGuid(), OrganizationRole.CustomerAdmin));
        await factory.WithDbAsync(async db =>
        {
            db.CustomerPrices.Add(new CustomerPrice { OrganizationId = org.Id, CatalogItemId = pricedAnnual, MarginPercent = 10m });
            var order = new Order { OrganizationId = org.Id, Number = "CAT02-" + Guid.NewGuid().ToString("N")[..8] };
            db.Orders.Add(order);
            db.OrderLines.Add(new OrderLine { OrderId = order.Id, CatalogItemId = orderedAnnual, Quantity = 1 });
            return await db.SaveChangesAsync();
        });
        // An annual item the partner created by hand, unpublished and without margin: not the sync's, never removed.
        var partnerAnnual = await AsAsync(factory, partner, async db =>
        {
            var item = new CatalogItem
            {
                Sku = $"OWN-{Guid.NewGuid():N}"[..20],
                Name = "Propio anual",
                MicrosoftName = "Propio anual",
                Category = await db.ProductCategories.FirstAsync(),
                Kind = CatalogItemKind.Microsoft365License,
                TermDuration = "P1Y",
                BillingCycle = "annual",
                PartnerCenterProductId = Basic,
                PartnerCenterSkuId = "0007",
                PartnerCenterAvailabilityId = "AV0007",
            };
            db.CatalogItems.Add(item);
            await db.SaveChangesAsync();
            return item.Id;
        });
        OfferSkus(factory, ("0001", [("P1Y", "annual")]), ("0002", [("P1Y", "annual")]), ("0003", [("P1Y", "annual")]),
            ("0004", [("P1Y", "annual")]), ("0005", [("P1Y", "annual")]), ("0006", [("P1Y", "monthly")]), ("0007", [("P1Y", "annual")]));

        var run = await RunAsync(factory);
        var items = (await AllItemsAsync(factory)).ToDictionary(i => i.Id);

        Assert.Equal(SyncStatus.Succeeded, run.Status);
        // The removed draft's offer is skipped from now on (P1Y/annual is not allowed).
        Assert.Equal((1, 0, 1), (run.ItemsCleaned, run.ItemsCreated, run.ItemsSkipped));
        Assert.True(items[untouchedAnnual].IsDeleted);
        Assert.All(new[] { publishedAnnual, editedAnnual, pricedAnnual, orderedAnnual, allowedMonthly, partnerAnnual },
            id => Assert.False(items[id].IsDeleted));
        // Existing items keep syncing whatever their term: the published annual one gets its availability as before.
        Assert.Equal(("AV0002", (DateTimeOffset?)null), (items[publishedAnnual].PartnerCenterAvailabilityId, items[publishedAnnual].UnavailableSince));
        var audit = await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking()
            .SingleAsync(a => a.EntityId == untouchedAnnual && a.Action == "Deleted"));
        Assert.Equal((null, run.Id.ToString()), (audit.ActorObjectId, audit.CorrelationId));

        // Idempotent: a second run removes nothing more, creates nothing and writes no audit.
        var audits = await factory.WithDbAsync(db => db.AuditEntries.CountAsync(a => a.EntityType == nameof(CatalogItem)));
        var second = await RunAsync(factory);
        Assert.Equal((0, 0, 0, 1), (second.ItemsCleaned, second.ItemsCreated, second.ItemsUpdated, second.ItemsSkipped));
        Assert.Equal(audits, await factory.WithDbAsync(db => db.AuditEntries.CountAsync(a => a.EntityType == nameof(CatalogItem))));
        Assert.Equal(6 + 1, await factory.WithDbAsync(db => db.CatalogItems.CountAsync()));
    }

    [Fact]
    public async Task ItemsWithoutASyncAuditTrail_AreNeverRemoved()
    {
        using var factory = new ApiFactory();
        await SeedPublishedAsync(factory);
        // An unpublished annual item seeded by a system process outside any catalog sync run (no correlation ID).
        var seeded = await factory.WithDbAsync(async db =>
        {
            var item = new CatalogItem
            {
                Sku = $"SEED-{Guid.NewGuid():N}"[..20],
                Name = "Semilla",
                MicrosoftName = "Semilla",
                Category = await db.ProductCategories.FirstAsync(),
                Kind = CatalogItemKind.Microsoft365License,
                TermDuration = "P1Y",
                BillingCycle = "annual",
                PartnerCenterProductId = Basic,
                PartnerCenterSkuId = "0001",
                PartnerCenterAvailabilityId = "AV0001",
            };
            db.CatalogItems.Add(item);
            await db.SaveChangesAsync();
            return item.Id;
        });
        OfferSkus(factory, ("0001", [("P1Y", "annual")]));

        var run = await RunAsync(factory);

        Assert.Equal(0, run.ItemsCleaned);
        Assert.False((await AllItemsAsync(factory)).Single(i => i.Id == seeded).IsDeleted);
    }

    [Fact]
    public async Task DraftRemovedBySync_ComesBack_WhenItsCombinationIsAllowedAgain()
    {
        using var factory = new ApiFactory();
        await SeedPublishedAsync(factory);
        var legacyRun = await SeedCatalogRunAsync(factory);
        var draft = await SeedSyncDraftAsync(factory, legacyRun, "0001", "P1M", "monthly");
        var cleanupRun = await SeedCatalogRunAsync(factory);
        await AsAsync(factory, new SystemActor(cleanupRun.ToString()), async db =>
        {
            db.CatalogItems.Remove(await db.CatalogItems.SingleAsync(i => i.Id == draft));
            return await db.SaveChangesAsync();
        });
        var sku = (await AllItemsAsync(factory)).Single().Sku;
        OfferSkus(factory, ("0001", [("P1M", "monthly")]));

        var run = await RunAsync(factory);
        var items = await AllItemsAsync(factory);

        Assert.Equal((1, 0), (run.ItemsCreated, run.ItemsCleaned));
        var back = Assert.Single(items);
        Assert.Equal((draft, sku, false, false), (back.Id, back.Sku, back.IsDeleted, back.IsPublished));
    }

    [Fact]
    public async Task DraftThePartnerDeleted_IsNotCreatedAgain()
    {
        using var factory = new ApiFactory();
        await SeedPublishedAsync(factory);
        var legacyRun = await SeedCatalogRunAsync(factory);
        var draft = await SeedSyncDraftAsync(factory, legacyRun, "0001", "P1M", "monthly");
        await AsAsync(factory, new Partner(Guid.NewGuid()), async db =>
        {
            db.CatalogItems.Remove(await db.CatalogItems.SingleAsync(i => i.Id == draft));
            return await db.SaveChangesAsync();
        });
        OfferSkus(factory, ("0001", [("P1M", "monthly")]));

        var run = await RunAsync(factory);

        Assert.Equal((0, 0), (run.ItemsCreated, run.ItemsSkipped));
        Assert.True(Assert.Single(await AllItemsAsync(factory)).IsDeleted);
    }
}
