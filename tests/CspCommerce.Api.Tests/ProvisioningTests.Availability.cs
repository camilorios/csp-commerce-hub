using System.Net;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Marketplace;
using CspCommerce.Api.PartnerCenter;
using CspCommerce.Api.Provisioning;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CspCommerce.Api.Tests;

/// <summary>
/// PROV-AVAIL-01: a purchase resolves the current availability before creating its cart, refreshes it once when Partner
/// Center answers 400019, keeps Partner Center's code, description and the cart's line errors, and never buys twice.
/// </summary>
public sealed partial class ProvisioningTests
{
    private const string Product = "CFQ7TTC0LH18";
    private const string StoredAvailability = "CFQ7TTC0J1FV";

    private static PcAvailability Monthly(string id, string? segment = null) =>
        new(id, $"{Product}:0001:{id}", true, [new PcTerm("P1M", "monthly", "1 month"), new PcTerm("P1M", "annual", "1 month annual")], segment);

    private static PcAvailability AnnualOnly(string id) => new(id, $"{Product}:0001:{id}", true, [new PcTerm("P1Y", "annual", "1 year")]);

    private void Offer(params PcAvailability[] availabilities) => _factory.PartnerCenter.Availabilities[$"{Product}/0001"] = [.. availabilities];

    private Task<string?> StoredAvailabilityAsync(Guid itemId) =>
        _factory.WithDbAsync(db => db.CatalogItems.Where(i => i.Id == itemId).Select(i => i.PartnerCenterAvailabilityId).SingleAsync());

    private IEnumerable<string> CartBodies() =>
        _factory.PartnerCenter.Writes.Where(w => w.PathAndQuery.EndsWith("/carts", StringComparison.Ordinal)).Select(w => w.Body ?? "");

    [Fact]
    public async Task Live_Purchase_UsesCurrentAvailability_AndUpdatesTheCatalog()
    {
        Create("Live");
        var seed = await SeedAsync();
        // The stored availability was retired; Partner Center now offers another one for P1M monthly (and one for P1Y).
        Offer(AnnualOnly("CFQ7TTC0YEAR"), Monthly("CFQ7TTC0P3GQ"));
        _factory.PartnerCenter.RetiredAvailabilities[StoredAvailability] = true;
        var order = await ApprovedOrderAsync(seed.OrgId, new AddOrderLineRequest(seed.ItemId, 1, null, null));

        Assert.Equal(HttpStatusCode.Accepted, (await ProvisionAsync(order, dryRun: false)).StatusCode);
        var op = (await WaitForOperationsAsync(order, 1)).Single();

        Assert.Equal(ProvisioningStatus.Succeeded, op.Status);
        Assert.Equal("CFQ7TTC0P3GQ", await StoredAvailabilityAsync(seed.ItemId));
        Assert.Contains($"{Product}:0001:CFQ7TTC0P3GQ", Assert.Single(CartBodies()));
        Assert.Contains($"{Product}:0001:CFQ7TTC0P3GQ", op.RequestPayload);
        // Read in the customer's own market (the test organization is in CO), read-only.
        Assert.Contains(_factory.PartnerCenter.Requests, r => r.Method == HttpMethod.Get && r.PathAndQuery.Contains("/availabilities?country=CO"));
        // The catalog change is audited like any other edit.
        var audited = await _factory.WithDbAsync(db => db.AuditEntries
            .Where(a => a.EntityType == nameof(CatalogItem) && a.EntityId == seed.ItemId && a.Action == "Updated").Select(a => a.ChangedProperties).ToListAsync());
        Assert.Contains(audited, p => p!.Contains(nameof(CatalogItem.PartnerCenterAvailabilityId)));
        Assert.Equal(OrderStatus.Provisioned, (await ReloadAsync(order)).Status);
    }

    [Fact]
    public async Task Live_Purchase_WhenNoAvailabilityMatches_FailsWithoutCreatingACart()
    {
        Create("Live");
        var seed = await SeedAsync();
        Offer(AnnualOnly("CFQ7TTC0YEAR"), Monthly("CFQ7TTC0OFF1") with { IsPurchasable = false });
        var order = await ApprovedOrderAsync(seed.OrgId, new AddOrderLineRequest(seed.ItemId, 1, null, null));

        await ProvisionAsync(order, dryRun: false);
        var op = (await WaitForOperationsAsync(order, 1)).Single();

        Assert.Equal(ProvisioningStatus.Failed, op.Status);
        Assert.Equal(ProvisioningFailureCodes.AvailabilityNotFound, op.FailureCode);
        Assert.Contains("P1M", op.Error);
        Assert.Empty(_factory.PartnerCenter.Writes);
        Assert.Equal(StoredAvailability, await StoredAvailabilityAsync(seed.ItemId));
        Assert.Equal(OrderStatus.ProvisioningFailed, (await ReloadAsync(order)).Status);
    }

    [Fact]
    public async Task Live_Purchase_WhenTheLookupFails_FailsRetryably_AndSendsNothing()
    {
        Create("Live");
        var seed = await SeedAsync();
        _factory.PartnerCenter.AvailabilitiesFailure = HttpStatusCode.Forbidden;
        var order = await ApprovedOrderAsync(seed.OrgId, new AddOrderLineRequest(seed.ItemId, 1, null, null));

        await ProvisionAsync(order, dryRun: false);
        var failed = (await WaitForOperationsAsync(order, 1)).Single();

        Assert.Equal(ProvisioningStatus.Failed, failed.Status);
        Assert.Equal(ProvisioningFailureCodes.AvailabilityLookupFailed, failed.FailureCode);
        Assert.Contains("Retry later", failed.Error);
        Assert.Empty(_factory.PartnerCenter.Writes);

        // Retrying once Partner Center answers again completes the purchase.
        _factory.PartnerCenter.AvailabilitiesFailure = null;
        Assert.Equal(HttpStatusCode.Accepted, (await ProvisionAsync(await ReloadAsync(order), dryRun: false)).StatusCode);
        var ops = await WaitForOperationsAsync(order, 2);
        Assert.Equal(ProvisioningStatus.Succeeded, ops.OrderBy(o => o.CreatedAt).Last().Status);
        Assert.Single(CartBodies());
    }

    [Fact]
    public async Task Live_Purchase_On400019_RefreshesTheAvailability_AndRetriesOnceWithANewCart()
    {
        Create("Live");
        var seed = await SeedAsync();
        // The listing still shows the stored availability, but a cart that references it is refused (as in dev).
        Offer(Monthly(StoredAvailability), Monthly("CFQ7TTC0P3GQ"));
        _factory.PartnerCenter.RetiredAvailabilities[StoredAvailability] = true;
        _factory.PartnerCenter.RetiredLineErrorShownOnCreate = false;
        var order = await ApprovedOrderAsync(seed.OrgId, new AddOrderLineRequest(seed.ItemId, 1, null, null));

        await ProvisionAsync(order, dryRun: false);
        var op = (await WaitForOperationsAsync(order, 1)).Single();

        Assert.Equal(ProvisioningStatus.Succeeded, op.Status);
        Assert.Equal(2, _factory.PartnerCenter.CartsCreated);
        Assert.Equal(2, _factory.PartnerCenter.CheckoutCounts.Count);
        Assert.Single(_factory.PartnerCenter.Orders);
        Assert.Equal("CFQ7TTC0P3GQ", await StoredAvailabilityAsync(seed.ItemId));
        // The first rejection stays on the operation for the record.
        Assert.Equal("400019", Assert.Single(op.PartnerCenterError!.LineErrors).ErrorCode);
        Assert.Null(op.FailureCode);
    }

    [Fact]
    public async Task Live_Purchase_On400019Twice_Fails_WithoutAThirdAttempt_AndKeepsPartnerCentersDetail()
    {
        Create("Live");
        var seed = await SeedAsync();
        Offer(Monthly(StoredAvailability), Monthly("CFQ7TTC0P3GQ"), Monthly("CFQ7TTC0ZZZZ"));
        _factory.PartnerCenter.RetiredAvailabilities[StoredAvailability] = true;
        _factory.PartnerCenter.RetiredAvailabilities["CFQ7TTC0P3GQ"] = true;
        _factory.PartnerCenter.RetiredLineErrorShownOnCreate = false;
        // Partner Center's 400 carries no code: only the cart's line error says why.
        _factory.PartnerCenter.RetiredCheckoutErrorCode = 0;
        var order = await ApprovedOrderAsync(seed.OrgId, new AddOrderLineRequest(seed.ItemId, 1, null, null));

        await ProvisionAsync(order, dryRun: false);
        var op = (await WaitForOperationsAsync(order, 1)).Single();

        Assert.Equal(ProvisioningStatus.Failed, op.Status);
        Assert.Equal(ProvisioningFailureCodes.AvailabilityRetired, op.FailureCode);
        Assert.Equal(2, _factory.PartnerCenter.CartsCreated);
        Assert.Empty(_factory.PartnerCenter.Orders);
        Assert.DoesNotContain(CartBodies(), b => b.Contains("CFQ7TTC0ZZZZ"));
        var detail = op.PartnerCenterError!;
        Assert.Equal(400, detail.HttpStatus);
        Assert.Equal("The cart has errors.", detail.Description);
        var lineError = Assert.Single(detail.LineErrors);
        Assert.Equal("400019", lineError.ErrorCode);
        Assert.Equal("Availability CFQ7TTC0P3GQ referenced by line item 0 was not found.", lineError.ErrorDescription);
        Assert.Contains("Availability CFQ7TTC0P3GQ referenced by line item 0 was not found.", op.Error);
        Assert.Contains("The cart has errors.", op.Error);
    }

    [Fact]
    public async Task Live_Retry_AfterA400019Failure_ReplacesTheUnsubmittedCart_AndBuysOnlyOnce()
    {
        Create("Live");
        var seed = await SeedAsync();
        Offer(Monthly(StoredAvailability));
        _factory.PartnerCenter.RetiredAvailabilities[StoredAvailability] = true;
        var order = await ApprovedOrderAsync(seed.OrgId, new AddOrderLineRequest(seed.ItemId, 1, null, null));

        await ProvisionAsync(order, dryRun: false);
        var first = (await WaitForOperationsAsync(order, 1)).Single();
        // Partner Center refused it and offers nothing else: failed, no third cart, nothing bought.
        Assert.Equal(ProvisioningStatus.Failed, first.Status);
        Assert.Equal(ProvisioningFailureCodes.AvailabilityRetired, first.FailureCode);
        Assert.Equal(1, _factory.PartnerCenter.CartsCreated);

        // Microsoft publishes the new availability; the partner retries the same order.
        Offer(Monthly("CFQ7TTC0P3GQ"));
        Assert.Equal(HttpStatusCode.Accepted, (await ProvisionAsync(await ReloadAsync(order), dryRun: false)).StatusCode);
        var ops = await WaitForOperationsAsync(order, 2);
        var retry = ops.OrderBy(o => o.CreatedAt).Last();

        Assert.Equal(ProvisioningStatus.Succeeded, retry.Status);
        Assert.Equal(2, _factory.PartnerCenter.CartsCreated);
        Assert.Single(_factory.PartnerCenter.Orders);
        Assert.Equal(OrderStatus.Provisioned, (await ReloadAsync(order)).Status);
        // And it cannot be bought again.
        Assert.Equal(HttpStatusCode.Conflict, (await ProvisionAsync(await ReloadAsync(order), dryRun: false)).StatusCode);
        Assert.Single(_factory.PartnerCenter.Orders);
    }

    [Fact]
    public async Task Live_Purchase_KeepsPartnerCentersDescription_OnAnyRejection()
    {
        Create("Live");
        var seed = await SeedAsync();
        var order = await ApprovedOrderAsync(seed.OrgId, new AddOrderLineRequest(seed.ItemId, 1, null, null));
        // Availability read, then the cart creation is rejected for another reason.
        var original = _factory.PartnerCenter.AvailabilityFallback!;
        _factory.PartnerCenter.AvailabilityFallback = (p, s) =>
        {
            _factory.PartnerCenter.ScriptedResponses.Enqueue(() => FakePartnerCenter.Error(HttpStatusCode.BadRequest, 800036, "The quantity is above the maximum allowed."));
            return original(p, s);
        };

        await ProvisionAsync(order, dryRun: false);
        var op = (await WaitForOperationsAsync(order, 1)).Single();

        Assert.Equal(ProvisioningStatus.Failed, op.Status);
        Assert.Equal(ProvisioningFailureCodes.PartnerCenterRejected, op.FailureCode);
        Assert.Equal("800036", op.PartnerCenterError!.Code);
        Assert.Contains("The quantity is above the maximum allowed.", op.Error);
        Assert.Empty(_factory.PartnerCenter.Orders);
    }

    [Fact]
    public async Task CatalogSync_RenewsRetiredAvailabilities_OfExistingCatalogItems()
    {
        Create("Live");
        var seed = await SeedAsync();
        Offer(Monthly("CFQ7TTC0P3GQ"));
        _factory.PartnerCenter.Skus[Product] = [new PcSku("0001", "Business Basic", 1, 300, false, ["monthly"])];
        var price = await _factory.WithDbAsync(db => db.CatalogItems.Where(i => i.Id == seed.ItemId)
            .Select(i => new { i.CostUsd, i.DefaultMarginPercent, i.IsPublished }).SingleAsync());

        var run = await _factory.WithServicesAsync(async (sp, db) =>
            await sp.GetRequiredService<CatalogSyncService>().SyncCatalogAsync(db, "test", CancellationToken.None));
        var again = await _factory.WithServicesAsync(async (sp, db) =>
            await sp.GetRequiredService<CatalogSyncService>().SyncCatalogAsync(db, "test", CancellationToken.None));

        Assert.Equal((1, 0, 0), (run.Updated, run.Failed, run.Retired));
        Assert.Equal((0, 0, 0), (again.Updated, again.Failed, again.Created));
        Assert.Equal("CFQ7TTC0P3GQ", await StoredAvailabilityAsync(seed.ItemId));
        var after = await _factory.WithDbAsync(db => db.CatalogItems.Where(i => i.Id == seed.ItemId)
            .Select(i => new { i.CostUsd, i.DefaultMarginPercent, i.IsPublished }).SingleAsync());
        Assert.Equal(price, after);
        Assert.Empty(_factory.PartnerCenter.Writes);
    }
}
