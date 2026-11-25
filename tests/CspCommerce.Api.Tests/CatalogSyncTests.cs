using System.Net;
using System.Net.Http.Json;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Marketplace;
using CspCommerce.Api.Organizations;
using CspCommerce.Api.PartnerCenter;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Tests;

/// <summary>
/// CATALOG-SYNC-01: the catalog synced from Partner Center (simulated, read-only) as one more sync kind. Existing items get
/// their IDs, Microsoft name and cost without touching margin, price or publication; items Partner Center stopped offering
/// are marked unavailable; new offers enter as unpublished drafts; a repeated run changes nothing; a failed read is partial.
/// </summary>
public sealed class CatalogSyncTests : IDisposable
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;
    private const string Basic = "CFQ7TTC0LH18";
    private const string E5 = "CFQ7TTC0LFLZ";

    private readonly ApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    private static PcAvailability Availability(string product, string id, params (string Term, string Cycle)[] terms) =>
        new(id, $"{product}:0001:{id}", true, terms.Select(t => new PcTerm(t.Term, t.Cycle, null)).ToList());

    private async Task<SyncRunDto> RunAsync()
    {
        var client = _factory.CreateClientAs(TestUser.Operator());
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

    private Task<CatalogItem> ItemAsync(Guid id) => _factory.WithDbAsync(db => db.CatalogItems.AsNoTracking().SingleAsync(i => i.Id == id));

    private async Task<Guid> SeedItemAsync(string product, string sku, string availability, string name, string? microsoftName = null,
        decimal cost = 6m, decimal margin = 25m, decimal? fixedPrice = 15m, bool published = true, string term = "P1M", string cycle = "monthly")
    {
        return await _factory.WithDbAsync(async db =>
        {
            var category = await db.ProductCategories.FirstOrDefaultAsync(c => c.Slug == "business")
                ?? new ProductCategory { Name = "Business", Slug = "business" };
            var item = new CatalogItem
            {
                Sku = $"T-{Guid.NewGuid():N}"[..20],
                Name = name,
                MicrosoftName = microsoftName,
                Category = category,
                CostUsd = cost,
                DefaultMarginPercent = margin,
                FixedListPriceUsd = fixedPrice,
                IsPublished = published,
                TermDuration = term,
                BillingCycle = cycle,
                PartnerCenterProductId = product,
                PartnerCenterSkuId = sku,
                PartnerCenterAvailabilityId = availability,
            };
            db.CatalogItems.Add(item);
            await db.SaveChangesAsync();
            return item.Id;
        });
    }

    private Task AddPriceAsync(string product, string sku, string term, string cycle, decimal cost) =>
        _factory.WithDbAsync(async db =>
        {
            db.PriceListEntries.Add(new PriceListEntry
            {
                Market = "GT",
                Currency = "USD",
                ProductId = product,
                SkuId = sku,
                ProductTitle = "P",
                SkuTitle = "S",
                TermDuration = term,
                BillingCycle = cycle,
                UnitPrice = cost,
            });
            return await db.SaveChangesAsync();
        });

    [Fact]
    public async Task UpdatesIdsNamesAndCost_WithoutTouchingMarginPriceOrPublication()
    {
        var followsMicrosoft = await SeedItemAsync(Basic, "0001", "OLD1", "Microsoft 365 Business Basic", microsoftName: "Microsoft 365 Business Basic");
        var renamed = await SeedItemAsync(Basic, "0001", "OLD2", "Básico para pymes", microsoftName: "Microsoft 365 Business Basic",
            term: "P1Y", cycle: "annual", margin: 30m, fixedPrice: null, published: false);
        _factory.PartnerCenter.Skus[Basic] = [new PcSku("0001", "Microsoft 365 Business Basic (new)", 1, 300, false, null)];
        _factory.PartnerCenter.Availabilities[$"{Basic}/0001"] =
            [Availability(Basic, "NEW1", ("P1M", "monthly")), Availability(Basic, "NEW2", ("P1Y", "annual"))];
        await AddPriceAsync(Basic, "0001", "P1M", "monthly", 7.5m);

        var run = await RunAsync();
        var a = await ItemAsync(followsMicrosoft);
        var b = await ItemAsync(renamed);

        Assert.Equal(SyncStatus.Succeeded, run.Status);
        Assert.Equal((2, 0, 0, 0), (run.ItemsUpdated, run.ItemsCreated, run.ItemsRetired, run.ItemsFailed));
        Assert.Equal(("NEW1", "Microsoft 365 Business Basic (new)", "Microsoft 365 Business Basic (new)", 7.5m), (a.PartnerCenterAvailabilityId, a.Name, a.MicrosoftName, a.CostUsd));
        Assert.Equal((25m, 15m, true), (a.DefaultMarginPercent, a.FixedListPriceUsd, a.IsPublished));
        // The partner's own name and choices stay; without a price-list row the cost stays too.
        Assert.Equal(("NEW2", "Básico para pymes", 6m), (b.PartnerCenterAvailabilityId, b.Name, b.CostUsd));
        Assert.Equal((30m, (decimal?)null, false), (b.DefaultMarginPercent, b.FixedListPriceUsd, b.IsPublished));
        Assert.Empty(_factory.PartnerCenter.Writes);
    }

    [Fact]
    public async Task ItemNoLongerOffered_IsMarkedUnavailable_NotDeleted_AndHiddenFromCustomers()
    {
        var gone = await SeedItemAsync(Basic, "0001", "AV1", "Business Basic");
        _factory.PartnerCenter.Skus[Basic] = [new PcSku("0001", "Business Basic", 1, 300, false, null)];
        // Only an annual availability remains: P1M monthly is not offered any more.
        _factory.PartnerCenter.Availabilities[$"{Basic}/0001"] = [Availability(Basic, "AVY", ("P1Y", "annual"))];
        var org = await _factory.SeedOrganizationAsync("Cat " + Guid.NewGuid(), (Guid.NewGuid(), OrganizationRole.CustomerAdmin));

        var run = await RunAsync();
        var item = await ItemAsync(gone);
        var customerView = await _factory.CreateClientAs(TestUser.Admin()).GetFromJsonAsync<PagedResult<CatalogItemDto>>($"/api/v1/marketplace/items?organizationId={org.Id}", Json);
        var adminView = await _factory.CreateClientAs(TestUser.Finance()).GetFromJsonAsync<List<CatalogItemAdminDto>>("/api/v1/marketplace/admin/items", Json);

        Assert.Equal(1, run.ItemsRetired);
        Assert.NotNull(item.UnavailableSince);
        Assert.Contains("P1M/monthly", item.UnavailableReason);
        Assert.False(item.IsDeleted);
        Assert.True(item.IsPublished);
        Assert.DoesNotContain(customerView!.Items, i => i.Id == gone);
        Assert.NotNull(adminView!.Single(i => i.Id == gone).UnavailableSince);
        Assert.False(NceRules.ValidatePurchase(item, 1).Allowed);

        // Microsoft offers it again: available again on the next run.
        _factory.PartnerCenter.Availabilities[$"{Basic}/0001"] = [Availability(Basic, "AV2", ("P1M", "monthly")), Availability(Basic, "AVY", ("P1Y", "annual"))];
        var back = await RunAsync();
        Assert.Equal((0, 1), (back.ItemsRetired, back.ItemsUpdated));
        Assert.Null((await ItemAsync(gone)).UnavailableSince);
    }

    [Fact]
    public async Task ProductGoneFromTheMarket_RetiresItsItems()
    {
        var gone = await SeedItemAsync(Basic, "0001", "AV1", "Business Basic");
        // No SKUs entry: Partner Center answers 404 for the product.
        var run = await RunAsync();

        Assert.Equal((1, SyncStatus.Succeeded), (run.ItemsRetired, run.Status));
        Assert.NotNull((await ItemAsync(gone)).UnavailableSince);
    }

    [Fact]
    public async Task NewOffers_EnterAsUnpublishedDrafts_WithoutMargin()
    {
        await SeedItemAsync(Basic, "0001", "AV1", "Business Basic");
        _factory.PartnerCenter.Skus[Basic] =
            [new PcSku("0001", "Business Basic", 1, 300, false, null), new PcSku("0002", "Business Basic (no Teams)", 1, 300, false, null), new PcSku("9999", "Trial", 1, 25, true, null)];
        _factory.PartnerCenter.Availabilities[$"{Basic}/0001"] = [Availability(Basic, "AV1", ("P1M", "monthly"))];
        _factory.PartnerCenter.Availabilities[$"{Basic}/0002"] = [Availability(Basic, "AVN", ("P1Y", "monthly"), ("P1Y", "annual"), ("P1M", "annual"))];
        _factory.PartnerCenter.Availabilities[$"{Basic}/9999"] = [Availability(Basic, "AVT", ("P1M", "monthly"))];
        await AddPriceAsync(Basic, "0002", "P1Y", "monthly", 7m);
        // A recommended product of the products mirror that is not in the catalog yet.
        await _factory.WithDbAsync(async db =>
        {
            db.PartnerCenterProducts.Add(new PartnerCenterProduct { ProductId = E5, Country = "GT", TargetView = "OnlineServices", Title = "Microsoft 365 E5" });
            return await db.SaveChangesAsync();
        });
        _factory.PartnerCenter.Skus[E5] = [new PcSku("0001", "Microsoft 365 E5", 1, 1000, false, null)];
        _factory.PartnerCenter.Availabilities[$"{E5}/0001"] = [Availability(E5, "AVE5", ("P1M", "monthly"))];

        var run = await RunAsync();
        var drafts = await _factory.WithDbAsync(db => db.CatalogItems.AsNoTracking().Include(i => i.Category).Where(i => i.Name != "Business Basic").ToListAsync());

        // 0002 P1Y monthly and E5 P1M monthly; the trial and the unsupported P1M annual are left out, and P1Y annual is
        // skipped because it is not in PartnerCenter:CatalogDraftTermCycles (CATALOG-SYNC-02).
        Assert.Equal((2, 1), (run.ItemsCreated, run.ItemsSkipped));
        Assert.Equal(2, drafts.Count);
        Assert.All(drafts, d => Assert.Equal((false, 0m, (decimal?)null), (d.IsPublished, d.DefaultMarginPercent, d.FixedListPriceUsd)));
        var noTeams = drafts.Single(d => d.PartnerCenterProductId == Basic);
        Assert.Equal(("0002", "AVN", "P1Y", "monthly", 7m, "business"), (noTeams.PartnerCenterSkuId, noTeams.PartnerCenterAvailabilityId, noTeams.TermDuration, noTeams.BillingCycle, noTeams.CostUsd, noTeams.Category!.Slug));
        var e5 = drafts.Single(d => d.PartnerCenterProductId == E5);
        Assert.Equal(("Microsoft 365 E5", CatalogSyncService.UnclassifiedSlug), (e5.Name, e5.Category!.Slug));
    }

    [Fact]
    public async Task RepeatedRun_IsIdempotent_AndWritesNoAudit()
    {
        await SeedItemAsync(Basic, "0001", "OLD", "Business Basic");
        _factory.PartnerCenter.Skus[Basic] = [new PcSku("0001", "Business Basic", 1, 300, false, null), new PcSku("0002", "Business Basic X", 1, 300, false, null)];
        _factory.PartnerCenter.Availabilities[$"{Basic}/0001"] = [Availability(Basic, "NEW", ("P1M", "monthly"))];
        _factory.PartnerCenter.Availabilities[$"{Basic}/0002"] = [Availability(Basic, "AVX", ("P1M", "monthly"))];

        var first = await RunAsync();
        var audits = await _factory.WithDbAsync(db => db.AuditEntries.CountAsync(a => a.EntityType == nameof(CatalogItem)));
        var second = await RunAsync();
        var auditsAfter = await _factory.WithDbAsync(db => db.AuditEntries.CountAsync(a => a.EntityType == nameof(CatalogItem)));

        Assert.Equal((1, 1), (first.ItemsUpdated, first.ItemsCreated));
        Assert.Equal((0, 0, 0, 0, SyncStatus.Succeeded), (second.ItemsUpdated, second.ItemsCreated, second.ItemsRetired, second.ItemsFailed, second.Status));
        Assert.Equal(audits, auditsAfter);
        Assert.Equal(2, await _factory.WithDbAsync(db => db.CatalogItems.CountAsync()));
    }

    [Fact]
    public async Task FailedRead_IsPartial_AndLeavesThatProductsItemsAsTheyAre()
    {
        var fine = await SeedItemAsync(Basic, "0001", "OLD", "Business Basic");
        var unreadable = await SeedItemAsync(E5, "0001", "E5OLD", "E5");
        _factory.PartnerCenter.Skus[Basic] = [new PcSku("0001", "Business Basic", 1, 300, false, null)];
        _factory.PartnerCenter.Availabilities[$"{Basic}/0001"] = [Availability(Basic, "NEW", ("P1M", "monthly"))];
        _factory.PartnerCenter.FailingSkuProducts[E5] = true;

        var run = await RunAsync();

        Assert.Equal(SyncStatus.CompletedWithErrors, run.Status);
        Assert.Equal((1, 1, 0), (run.ItemsUpdated, run.ItemsFailed, run.ItemsRetired));
        Assert.Contains(E5, run.Error);
        Assert.Equal("NEW", (await ItemAsync(fine)).PartnerCenterAvailabilityId);
        var untouched = await ItemAsync(unreadable);
        Assert.Equal(("E5OLD", (DateTimeOffset?)null), (untouched.PartnerCenterAvailabilityId, untouched.UnavailableSince));
    }

    [Fact]
    public async Task CatalogScreen_ShowsTheLastSync_ToPartnerStaffOnly()
    {
        await SeedItemAsync(Basic, "0001", "AV1", "Business Basic");
        var run = await RunAsync();

        var status = await _factory.CreateClientAs(TestUser.Finance()).GetFromJsonAsync<CatalogSyncStatusDto>("/api/v1/marketplace/admin/catalog-sync", Json);
        var customer = await _factory.CreateClientAs(TestUser.Customer()).GetAsync("/api/v1/marketplace/admin/catalog-sync");

        Assert.Equal(run.Id, status!.LastRun!.Id);
        Assert.Equal(1, status.LastRun.ItemsRetired);
        Assert.Equal(1, status.UnavailableItems);
        Assert.False(status.Enabled);
        Assert.Equal(HttpStatusCode.Forbidden, customer.StatusCode);
    }
}
