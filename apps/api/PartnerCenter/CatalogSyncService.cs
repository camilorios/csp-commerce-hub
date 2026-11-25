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
/// products mirror) enter as unpublished drafts with no margin, for the partner to review and publish. CATALOG-SYNC-02: only
/// for the term/billing-cycle combinations of <see cref="PartnerCenterOptions.CatalogDraftTermCycles"/> (by default
/// P1Y/monthly and P1M/monthly); other new offers are skipped and counted.</item>
/// <item>CATALOG-SYNC-02: drafts the sync itself created whose combination is no longer allowed are removed (soft delete,
/// audited) while nobody has touched them: never published, no margin or fixed price, no edit by a person (their whole
/// audit trail is the system actor inside catalog sync runs) and no orders, prices, audiences, plans, use cases or quotes
/// pointing at them. If the combination is allowed again, the same draft is restored instead of creating a new code.</item>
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
                .Select(i => new { i.Id, i.PartnerCenterProductId, i.PartnerCenterSkuId, i.TermDuration, i.BillingCycle, i.Sku, i.IsDeleted, i.DeletedBy })
                .ToListAsync(ct));
        var allowed = CatalogDraftTerms.Allowed(options.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var catalogRuns = (await db.SyncRuns.IgnoreQueryFilters().AsNoTracking().Where(r => r.Kind == SyncKind.Catalog).Select(r => r.Id).ToListAsync(ct))
            .Select(id => id.ToString()).Append(correlationId).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // CATALOG-SYNC-02: drafts this sync removed because their combination was not allowed (deleted by the system actor,
        // never by a person) do not block the offer: if it is allowed again, that same draft comes back.
        var removedBySync = await OwnedBySyncAsync(db,
            known.Where(k => k.IsDeleted && k.DeletedBy == null).Select(k => k.Id).ToList(), catalogRuns, ct);
        var restorable = known.Where(k => removedBySync.Contains(k.Id))
            .GroupBy(k => OfferKey(k.PartnerCenterProductId!, k.PartnerCenterSkuId!, k.TermDuration, k.BillingCycle))
            .ToDictionary(g => g.Key, g => g.First().Id);
        var knownOffers = known.Where(k => !removedBySync.Contains(k.Id))
            .Select(k => OfferKey(k.PartnerCenterProductId!, k.PartnerCenterSkuId!, k.TermDuration, k.BillingCycle)).ToHashSet();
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

        var removed = await RemoveDisallowedDraftsAsync(db, items, allowed, catalogRuns, ct);
        // A removed draft no longer blocks its offer (it is counted as skipped from now on, and restored if allowed again).
        foreach (var item in removed)
        {
            knownOffers.Remove(OfferKey(item.PartnerCenterProductId!, item.PartnerCenterSkuId!, item.TermDuration, item.BillingCycle));
        }
        var cleaned = removed.Count;

        int read = 0, created = 0, updated = 0, retired = 0, failed = 0, skipped = 0;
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
                if (!allowed.Contains(CatalogDraftTerms.Key(offer.Term, offer.Cycle)))
                {
                    // CATALOG-SYNC-02: a combination the partner does not sell (e.g. P1Y/annual by default).
                    skipped++;
                    continue;
                }
                if (restorable.TryGetValue(key, out var removedId))
                {
                    if (await RestoreAsync(db, removedId, offer, prices.GetValueOrDefault(key), ct))
                    {
                        knownOffers.Add(key);
                        created++;
                    }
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
            problems.Count == 0 ? null : Truncate($"Not read ({problems.Count}): {string.Join("; ", problems.Take(20))}"), retired, skipped, cleaned);
    }

    /// <summary>
    /// CATALOG-SYNC-02: removes (soft delete, audited as "Deleted" by the system actor with this run's correlation ID) the
    /// drafts this sync created whose term and billing cycle are no longer allowed, only while nobody has touched them, and
    /// takes them out of <paramref name="items"/>. Anything published, priced, edited by a person or referenced stays.
    /// </summary>
    private async Task<List<CatalogItem>> RemoveDisallowedDraftsAsync(
        AppDbContext db, List<CatalogItem> items, HashSet<string> allowed, HashSet<string> catalogRuns, CancellationToken ct)
    {
        var candidates = items.Where(i =>
                i.Kind == CatalogItemKind.Microsoft365License && !i.IsPublished && i.DefaultMarginPercent == 0m &&
                i.FixedListPriceUsd is null && i.MicrosoftName is not null && i.CreatedBy is null && i.UpdatedBy is null &&
                !allowed.Contains(CatalogDraftTerms.Key(i.TermDuration, i.BillingCycle)))
            .ToList();
        if (candidates.Count == 0)
        {
            return [];
        }
        var ids = candidates.Select(i => i.Id).ToList();
        var owned = await OwnedBySyncAsync(db, ids, catalogRuns, ct);
        var referenced = new HashSet<Guid>();
        referenced.UnionWith(await db.OrderLines.IgnoreQueryFilters().Where(l => ids.Contains(l.CatalogItemId)).Select(l => l.CatalogItemId).ToListAsync(ct));
        referenced.UnionWith(await db.CustomerPrices.IgnoreQueryFilters().Where(p => ids.Contains(p.CatalogItemId)).Select(p => p.CatalogItemId).ToListAsync(ct));
        referenced.UnionWith(await db.CatalogItemAudiences.IgnoreQueryFilters().Where(a => ids.Contains(a.CatalogItemId)).Select(a => a.CatalogItemId).ToListAsync(ct));
        referenced.UnionWith(await db.ManagedPlanEnrollments.IgnoreQueryFilters().Where(e => ids.Contains(e.CatalogItemId)).Select(e => e.CatalogItemId).ToListAsync(ct));
        referenced.UnionWith((await db.UseCaseItems.IgnoreQueryFilters().Where(u => u.CatalogItemId != null && ids.Contains(u.CatalogItemId.Value))
            .Select(u => u.CatalogItemId).ToListAsync(ct)).OfType<Guid>());
        // Quote requests point at an item by its code ("catalog:<sku>").
        var sources = candidates.Select(i => $"catalog:{i.Sku}").ToList();
        var quoted = (await db.QuoteRequests.IgnoreQueryFilters().Where(q => q.Source != null && sources.Contains(q.Source)).Select(q => q.Source!).ToListAsync(ct))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var removed = new List<CatalogItem>();
        foreach (var item in candidates)
        {
            if (!owned.Contains(item.Id) || referenced.Contains(item.Id) || quoted.Contains($"catalog:{item.Sku}"))
            {
                continue;
            }
            db.CatalogItems.Remove(item);
            items.Remove(item);
            removed.Add(item);
            logger.LogInformation("Catalog sync removed its draft {ItemId} ({Sku}): {Term}/{Cycle} is not in {Setting}",
                item.Id, item.Sku, item.TermDuration, item.BillingCycle, CatalogDraftTerms.ConfigurationKey);
        }
        return removed;
    }

    /// <summary>
    /// CATALOG-SYNC-02: of <paramref name="ids"/>, the catalog items the catalog sync created and nobody else ever changed: the
    /// audit trail has their creation by the system actor inside a catalog sync run, and every entry is the system actor inside
    /// a catalog sync run (any edit by a person, or by another process, keeps the item out). No audit trail, no ownership.
    /// </summary>
    private static async Task<HashSet<Guid>> OwnedBySyncAsync(AppDbContext db, List<Guid> ids, HashSet<string> catalogRuns, CancellationToken ct)
    {
        if (ids.Count == 0)
        {
            return [];
        }
        var trail = await db.AuditEntries.AsNoTracking()
            .Where(a => a.EntityType == nameof(CatalogItem) && ids.Contains(a.EntityId))
            .Select(a => new { a.EntityId, a.Action, a.ActorObjectId, a.CorrelationId })
            .ToListAsync(ct);
        return trail.GroupBy(a => a.EntityId)
            .Where(g => g.Any(a => a.Action == "Created") &&
                        g.All(a => a.ActorObjectId is null && a.CorrelationId is not null && catalogRuns.Contains(a.CorrelationId)))
            .Select(g => g.Key)
            .ToHashSet();
    }

    /// <summary>CATALOG-SYNC-02: brings back a draft this sync removed, now that its combination is allowed again.</summary>
    private static async Task<bool> RestoreAsync(AppDbContext db, Guid id, Offer offer, decimal cost, CancellationToken ct)
    {
        var item = await db.CatalogItems.IgnoreQueryFilters().SingleOrDefaultAsync(i => i.Id == id && i.IsDeleted, ct);
        var availability = item is null ? null : CatalogAvailability.Pick(offer.Availabilities, item);
        if (item is null || availability is null)
        {
            return false;
        }
        item.IsDeleted = false;
        item.DeletedAt = null;
        item.DeletedBy = null;
        item.IsPublished = false;
        item.UnavailableSince = null;
        item.UnavailableReason = null;
        item.PartnerCenterAvailabilityId = availability.Id;
        item.MicrosoftName = Clip(offer.Sku.Title, CatalogItem.MicrosoftNameMaxLength) ?? item.MicrosoftName;
        if (cost != 0m)
        {
            item.CostUsd = cost;
        }
        return true;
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
