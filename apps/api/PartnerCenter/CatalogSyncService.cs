using CspCommerce.Api.Domain;
using CspCommerce.Api.Marketplace;
using CspCommerce.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.PartnerCenter;

/// <summary>
/// CATALOG-SYNC-01: keeps the marketplace catalog in line with Partner Center, read-only (products → SKUs → availabilities,
/// in the catalog's market), as one more kind of the same sync (<see cref="SyncKind.Catalog"/>): same scheduler, run
/// history and "Sincronizar ahora".
/// <list type="bullet">
/// <item>Existing Microsoft items (license or software, mapped to a product and SKU, with term and billing cycle): the
/// current availability for their term and cycle, the SKU's Microsoft name (the item's own name follows it only while the
/// partner has not renamed it) and the Microsoft cost from the imported price list. Margin, fixed price, publication and
/// audience are never touched.</item>
/// <item>An item whose product, SKU, term or cycle Partner Center no longer offers is marked unavailable
/// (<see cref="CatalogItem.UnavailableSince"/>), never deleted; customers stop seeing it and it cannot be bought. It is
/// cleared when the offer returns.</item>
/// <item>New offers (another SKU, term or cycle of a product already in the catalog, or of a recommended product of the
/// products mirror) enter as unpublished drafts with no margin, for the partner to review and publish.</item>
/// </list>
/// A product or SKU whose read fails leaves its items as they are and counts as failed; the rest of the catalog continues.
/// </summary>
public sealed class CatalogSyncService(
    IPartnerCenterClient client,
    IOptions<PartnerCenterOptions> options,
    TimeProvider clock,
    ILogger<CatalogSyncService> logger)
{
    /// <summary>Category of new drafts that match no recommended category and no item of the same product.</summary>
    public const string UnclassifiedSlug = "por-clasificar";

    private sealed record Offer(PcSku Sku, string Term, string Cycle, List<PcAvailability> Availabilities);

    public async Task<SyncCounts> SyncCatalogAsync(AppDbContext db, string correlationId, CancellationToken ct)
    {
        var country = CatalogAvailability.CatalogCountry(options.Value);
        var now = clock.GetUtcNow();
        var items = (await db.CatalogItems
                .Where(i => (i.Kind == CatalogItemKind.Microsoft365License || i.Kind == CatalogItemKind.Software) &&
                            i.PartnerCenterProductId != null && i.PartnerCenterSkuId != null)
                .ToListAsync(ct))
            .Where(CatalogAvailability.CanResolve)
            .ToList();
        // Offers already in the catalog, deleted drafts included: a draft the partner deleted is not created again.
        var known = (await db.CatalogItems.IgnoreQueryFilters().AsNoTracking()
                .Where(i => i.PartnerCenterProductId != null && i.PartnerCenterSkuId != null)
                .Select(i => new { i.PartnerCenterProductId, i.PartnerCenterSkuId, i.TermDuration, i.BillingCycle, i.Sku })
                .ToListAsync(ct));
        var knownOffers = known.Select(k => OfferKey(k.PartnerCenterProductId!, k.PartnerCenterSkuId!, k.TermDuration, k.BillingCycle)).ToHashSet();
        var skuCodes = known.Select(k => k.Sku).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var allCodes = await db.CatalogItems.IgnoreQueryFilters().AsNoTracking().Select(i => i.Sku).ToListAsync(ct);
        skuCodes.UnionWith(allCodes);

        var recommended = (await db.PartnerCenterProducts.AsNoTracking()
                .Where(p => p.Country == country && p.TargetView == "OnlineServices").ToListAsync(ct))
            .Where(p => PriceListEndpoints.RecommendedFor(p.Title) is not null)
            .ToDictionary(p => p.ProductId, StringComparer.OrdinalIgnoreCase);
        var productIds = items.Select(i => i.PartnerCenterProductId!)
            .Concat(recommended.Keys)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var prices = await CostsAsync(db, ct);
        var categories = await db.ProductCategories.ToListAsync(ct);

        int read = 0, created = 0, updated = 0, retired = 0, failed = 0;
        var problems = new List<string>();
        foreach (var productId in productIds)
        {
            var productItems = items.Where(i => string.Equals(i.PartnerCenterProductId, productId, StringComparison.OrdinalIgnoreCase)).ToList();
            List<PcSku> skus;
            try
            {
                skus = await ReadAllAsync(client.GetSkusAsync(productId, country, correlationId, ct), ct);
            }
            catch (PartnerCenterException ex) when (ex.StatusCode == StatusCodes.Status404NotFound)
            {
                // The product is not offered in this market any more: its items are retired below.
                skus = [];
            }
            catch (Exception ex) when (ex is PartnerCenterException or HttpRequestException or System.Text.Json.JsonException)
            {
                failed += Math.Max(productItems.Count, 1);
                problems.Add($"{productId}: {Reason(ex)}");
                logger.LogWarning("Catalog sync could not read the SKUs of {ProductId} ({Country}): {Error}", productId, country, Reason(ex));
                continue;
            }

            var offers = new List<Offer>();
            var failedSkus = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var sku in skus.Where(s => !s.IsTrial))
            {
                List<PcAvailability> availabilities;
                try
                {
                    availabilities = await ReadAllAsync(client.GetAvailabilitiesAsync(productId, sku.Id, country, correlationId, ct), ct);
                }
                catch (PartnerCenterException ex) when (ex.StatusCode == StatusCodes.Status404NotFound)
                {
                    availabilities = [];
                }
                catch (Exception ex) when (ex is PartnerCenterException or HttpRequestException or System.Text.Json.JsonException)
                {
                    failedSkus.Add(sku.Id);
                    problems.Add($"{productId}:{sku.Id}: {Reason(ex)}");
                    logger.LogWarning("Catalog sync could not read the availabilities of {ProductId}:{SkuId} ({Country}): {Error}", productId, sku.Id, country, Reason(ex));
                    continue;
                }
                foreach (var group in availabilities.Where(a => a.IsPurchasable)
                             .SelectMany(a => (a.Terms ?? []).Where(t => t.Duration is not null && t.BillingCycle is not null)
                                 .Select(t => (Term: t.Duration!.ToUpperInvariant(), Cycle: t.BillingCycle!.ToLowerInvariant(), Availability: a)))
                             .GroupBy(x => (x.Term, x.Cycle)))
                {
                    offers.Add(new Offer(sku, group.Key.Term, group.Key.Cycle, group.Select(x => x.Availability).Distinct().ToList()));
                }
            }
            read += offers.Count;

            foreach (var item in productItems)
            {
                if (failedSkus.Contains(item.PartnerCenterSkuId!))
                {
                    failed++;
                    continue;
                }
                var sku = skus.FirstOrDefault(s => string.Equals(s.Id, item.PartnerCenterSkuId, StringComparison.OrdinalIgnoreCase));
                var offer = offers.FirstOrDefault(o => o.Sku == sku &&
                    string.Equals(o.Term, item.TermDuration, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(o.Cycle, item.BillingCycle, StringComparison.OrdinalIgnoreCase));
                var picked = offer is null ? null : CatalogAvailability.Pick(offer.Availabilities, item);
                if (picked is null)
                {
                    if (item.UnavailableSince is null)
                    {
                        item.UnavailableSince = now;
                        item.UnavailableReason = Clip(sku is null
                            ? $"Partner Center no longer offers {productId}:{item.PartnerCenterSkuId} in {country}."
                            : $"Partner Center offers no purchasable availability of {productId}:{sku.Id} for {item.TermDuration}/{item.BillingCycle} in {country}.",
                            CatalogItem.UnavailableReasonMaxLength);
                        retired++;
                        logger.LogInformation("Catalog item {ItemId} ({Sku}) marked unavailable: {Reason}", item.Id, item.Sku, item.UnavailableReason);
                    }
                    continue;
                }

                var changed = false;
                if (item.UnavailableSince is not null)
                {
                    item.UnavailableSince = null;
                    item.UnavailableReason = null;
                    changed = true;
                }
                if (!string.Equals(item.PartnerCenterAvailabilityId, picked.Id, StringComparison.Ordinal))
                {
                    logger.LogInformation("Catalog item {ItemId} ({Sku}): availability {Old} replaced by the current {New}", item.Id, item.Sku, item.PartnerCenterAvailabilityId, picked.Id);
                    item.PartnerCenterAvailabilityId = picked.Id;
                    changed = true;
                }
                if (Clip(sku!.Title, CatalogItem.MicrosoftNameMaxLength) is { Length: > 0 } microsoftName && microsoftName != item.MicrosoftName)
                {
                    // The partner's own name stays; an item still named as Microsoft named it follows the new name.
                    if (item.MicrosoftName is not null && item.Name == item.MicrosoftName)
                    {
                        item.Name = Clip(microsoftName, 200)!;
                    }
                    item.MicrosoftName = microsoftName;
                    changed = true;
                }
                if (prices.TryGetValue(OfferKey(productId, sku.Id, item.TermDuration, item.BillingCycle), out var cost) && cost != item.CostUsd)
                {
                    item.CostUsd = cost;
                    changed = true;
                }
                if (changed)
                {
                    updated++;
                }
            }

            foreach (var offer in offers)
            {
                var key = OfferKey(productId, offer.Sku.Id, offer.Term, offer.Cycle);
                if (knownOffers.Contains(key) || !NceRules.IsSupportedTerm(offer.Term, offer.Cycle))
                {
                    continue;
                }
                var draft = Draft(productId, offer, productItems, recommended.GetValueOrDefault(productId), categories, db, skuCodes, prices.GetValueOrDefault(key));
                if (draft is null)
                {
                    continue;
                }
                db.CatalogItems.Add(draft);
                knownOffers.Add(key);
                created++;
                logger.LogInformation("Catalog sync added draft {Sku} for {ProductId}:{SkuId} {Term}/{Cycle}", draft.Sku, productId, offer.Sku.Id, offer.Term, offer.Cycle);
            }
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            // A partner edited an item (concurrency stamp) or another process added the same draft: theirs stands; the next run retries.
            logger.LogWarning("Catalog sync could not save its changes ({Error}); the next run retries", ex.GetType().Name);
            db.ChangeTracker.Clear();
            return new SyncCounts(read, 0, 0, failed + 1, Truncate("The catalog changed while it was being synced; nothing was saved. Retry."), 0);
        }
        db.ChangeTracker.Clear();
        return new SyncCounts(read, created, updated, failed,
            problems.Count == 0 ? null : Truncate($"Not read ({problems.Count}): {string.Join("; ", problems.Take(20))}"), retired);
    }

    private CatalogItem? Draft(
        string productId, Offer offer, List<CatalogItem> productItems, PartnerCenterProduct? recommendedProduct,
        List<ProductCategory> categories, AppDbContext db, HashSet<string> skuCodes, decimal cost)
    {
        var category = PriceListEndpoints.RecommendedFor(offer.Sku.Title ?? recommendedProduct?.Title) is { } r
            ? categories.FirstOrDefault(c => c.Slug == r.Category)
            : null;
        category ??= productItems.FirstOrDefault()?.CategoryId is { } sameProduct ? categories.FirstOrDefault(c => c.Id == sameProduct) : null;
        if (category is null)
        {
            category = categories.FirstOrDefault(c => c.Slug == UnclassifiedSlug);
            if (category is null)
            {
                category = new ProductCategory { Name = "Por clasificar", Slug = UnclassifiedSlug, SortOrder = 999 };
                db.ProductCategories.Add(category);
                categories.Add(category);
            }
        }
        var name = Clip(offer.Sku.Title ?? recommendedProduct?.Title ?? $"{productId}:{offer.Sku.Id}", 200)!;
        var cycleCode = offer.Cycle switch { "monthly" => "M", "annual" => "A", "triennial" => "T", _ => "N" };
        var baseCode = Clip($"MS-{productId}-{offer.Sku.Id}-{offer.Term}-{cycleCode}".ToUpperInvariant(), 60)!;
        var code = baseCode;
        for (var n = 2; skuCodes.Contains(code); n++)
        {
            code = $"{baseCode}-{n}";
        }
        skuCodes.Add(code);
        var template = new CatalogItem
        {
            Sku = code,
            Name = name,
            CategoryId = category.Id,
            Category = category,
            Kind = CatalogItemKind.Microsoft365License,
            TermDuration = offer.Term,
            BillingCycle = offer.Cycle,
        };
        var availability = CatalogAvailability.Pick(offer.Availabilities, template);
        if (availability is null)
        {
            return null;
        }
        // A draft: unpublished and with no margin, so nothing is sold until the partner sets its price and publishes it.
        template.CostUsd = cost;
        template.DefaultMarginPercent = 0m;
        template.IsPublished = false;
        template.MinQuantity = Math.Max(offer.Sku.MinimumQuantity, 1);
        template.MaxQuantity = offer.Sku.MaximumQuantity >= template.MinQuantity ? offer.Sku.MaximumQuantity : 10000;
        template.PartnerCenterProductId = productId;
        template.PartnerCenterSkuId = offer.Sku.Id;
        template.PartnerCenterAvailabilityId = availability.Id;
        template.MicrosoftName = Clip(offer.Sku.Title, CatalogItem.MicrosoftNameMaxLength);
        return template;
    }

    /// <summary>The partner's cost per offer from the imported license-based price list (commercial), the latest effective row of each.</summary>
    private static async Task<Dictionary<string, decimal>> CostsAsync(AppDbContext db, CancellationToken ct) =>
        (await db.PriceListEntries.AsNoTracking().Where(e => e.Segment == null || e.Segment == "Commercial").ToListAsync(ct))
            .GroupBy(e => OfferKey(e.ProductId, e.SkuId, e.TermDuration, e.BillingCycle))
            .ToDictionary(g => g.Key, g => g.OrderByDescending(e => e.EffectiveStartDate).First().UnitPrice);

    private static string OfferKey(string productId, string skuId, string? term, string? cycle) =>
        $"{productId}:{skuId}:{term}:{cycle}".ToUpperInvariant();

    private static async Task<List<T>> ReadAllAsync<T>(IAsyncEnumerable<T> source, CancellationToken ct)
    {
        var list = new List<T>();
        await foreach (var x in source.WithCancellation(ct))
        {
            list.Add(x);
        }
        return list;
    }

    private static string Reason(Exception ex) => ex is PartnerCenterException pce
        ? $"HTTP {pce.StatusCode}{(pce.ErrorCode is { } c ? $" code {c}" : "")}"
        : ex.GetType().Name;

    private static string? Clip(string? value, int max) => value is { Length: var l } && l > max ? value[..max] : value;

    private static string Truncate(string value) => value.Length > 2000 ? value[..2000] : value;
}
