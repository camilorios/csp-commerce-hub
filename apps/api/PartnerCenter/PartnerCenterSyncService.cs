using CspCommerce.Api.Domain;
using CspCommerce.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.PartnerCenter;

public sealed record SyncCounts(int Read, int Created, int Updated, int Failed, string? Error = null);

/// <summary>
/// Idempotent, read-only mirroring of Partner Center data. Upserts by Partner Center identifiers, so re-running
/// a sync converges to the same state and only writes (and audits) real changes.
/// </summary>
public sealed class PartnerCenterSyncService(
    IPartnerCenterClient client,
    IOptions<PartnerCenterOptions> options,
    TimeProvider clock,
    ILogger<PartnerCenterSyncService> logger)
{
    private const int BatchSize = 200;

    public async Task<SyncCounts> SyncCustomersAsync(AppDbContext db, string correlationId, CancellationToken ct)
    {
        int read = 0, created = 0, updated = 0, failed = 0;
        var country = options.Value.DefaultCountryCode.ToUpperInvariant();
        var existing = await db.Organizations
            .Where(o => o.PartnerCenterTenantId != null)
            .ToDictionaryAsync(o => o.PartnerCenterTenantId!.Value, ct);

        await foreach (var customer in client.GetCustomersAsync(correlationId, ct))
        {
            read++;
            var name = customer.CompanyProfile?.CompanyName?.Trim();
            if (!Guid.TryParse(customer.Id, out var tenantId) || string.IsNullOrEmpty(name))
            {
                failed++;
                logger.LogWarning("Skipping Partner Center customer with invalid id or missing company name");
                continue;
            }
            name = name.Length > Organization.NameMaxLength ? name[..Organization.NameMaxLength] : name;

            if (existing.TryGetValue(tenantId, out var org))
            {
                // Country follows the partner's CSP market (the customer list does not include an address).
                if (org.Name != name || org.CountryCode != country)
                {
                    org.Name = name;
                    org.CountryCode = country;
                    updated++;
                }
            }
            else
            {
                org = new Organization
                {
                    Name = name,
                    CountryCode = country,
                    PartnerCenterTenantId = tenantId,
                };
                db.Organizations.Add(org);
                existing[tenantId] = org;
                created++;
            }

            if ((created + updated) % BatchSize == 0)
            {
                await db.SaveChangesAsync(ct);
            }
        }

        await db.SaveChangesAsync(ct);
        return new SyncCounts(read, created, updated, failed);
    }

    public async Task<SyncCounts> SyncSubscriptionsAsync(AppDbContext db, string correlationId, CancellationToken ct)
    {
        int read = 0, created = 0, updated = 0, failed = 0;
        var errors = new List<string>();
        var now = clock.GetUtcNow();

        var orgs = await db.Organizations.AsNoTracking()
            .Where(o => o.PartnerCenterTenantId != null)
            .Select(o => new { o.Id, TenantId = o.PartnerCenterTenantId!.Value })
            .ToListAsync(ct);
        if (options.Value.SubscriptionSyncTenantIds is { Length: > 0 } allowlist)
        {
            var allowed = allowlist.Select(Guid.Parse).ToHashSet();
            orgs = orgs.Where(o => allowed.Contains(o.TenantId)).ToList();
        }

        // Partner Center latency (~4 s per customer) dominates, so subscriptions are fetched for several customers
        // concurrently; database writes stay sequential on the single DbContext.
        var parallelism = Math.Max(1, options.Value.SubscriptionSyncParallelism);
        foreach (var batch in orgs.Chunk(parallelism * 4))
        {
            var fetched = new System.Collections.Concurrent.ConcurrentDictionary<Guid, (List<PcSubscription>? Items, PartnerCenterException? Error)>();
            await Parallel.ForEachAsync(batch, new ParallelOptions { MaxDegreeOfParallelism = parallelism, CancellationToken = ct }, async (org, token) =>
            {
                try
                {
                    var items = new List<PcSubscription>();
                    await foreach (var pc in client.GetSubscriptionsAsync(org.TenantId, correlationId, token))
                    {
                        items.Add(pc);
                    }
                    fetched[org.Id] = (items, null);
                }
                catch (PartnerCenterException ex)
                {
                    // Isolate per-customer failures (e.g. 403 when the reseller relationship was removed).
                    fetched[org.Id] = (null, ex);
                }
            });

            foreach (var org in batch)
            {
                var (items, error) = fetched[org.Id];
                if (error is not null)
                {
                    failed++;
                    errors.Add($"org {org.Id}: HTTP {error.StatusCode}{(error.ErrorCode is { } c ? $" code {c}" : "")}");
                    logger.LogWarning("Subscription sync failed for organization {OrganizationId}: {Status} {Code} (request {RequestId})",
                        org.Id, error.StatusCode, error.ErrorCode, error.RequestId);
                    continue;
                }

                var local = await db.CustomerSubscriptions
                    .Where(s => s.OrganizationId == org.Id)
                    .ToDictionaryAsync(s => s.PartnerCenterSubscriptionId, ct);
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                // Purchases recorded before Partner Center returned their subscription ID (SUBS-NEW-01), by PC order.
                var placeholders = local.Values.Where(s => s.HasPlaceholderId && s.PartnerCenterOrderId is not null)
                    .GroupBy(s => s.PartnerCenterOrderId!, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
                foreach (var pc in items!)
                {
                    read++;
                    seen.Add(pc.Id);
                    if (!local.ContainsKey(pc.Id) && pc.OrderId is { } pcOrder && placeholders.TryGetValue(pcOrder, out var candidates) &&
                        candidates.FirstOrDefault(c => c.OfferId is null || string.Equals(c.OfferId, pc.OfferId, StringComparison.OrdinalIgnoreCase)) is { } pending)
                    {
                        // Reconcile the purchase with the real subscription instead of listing it twice.
                        candidates.Remove(pending);
                        local.Remove(pending.PartnerCenterSubscriptionId);
                        pending.PartnerCenterSubscriptionId = pc.Id;
                        local[pc.Id] = pending;
                    }
                    if (!local.TryGetValue(pc.Id, out var sub))
                    {
                        sub = new CustomerSubscription { OrganizationId = org.Id, PartnerCenterSubscriptionId = pc.Id };
                        db.CustomerSubscriptions.Add(sub);
                        local[pc.Id] = sub;
                        created++;
                        Apply(sub, pc);
                    }
                    else if (Apply(sub, pc))
                    {
                        updated++;
                    }
                    sub.LastSyncedAt = now;
                }

                // A purchase Microsoft has not listed yet (up to 4 hours) is not missing: it keeps its "syncing" state.
                foreach (var missing in local.Values.Where(s => !seen.Contains(s.PartnerCenterSubscriptionId) && s.MissingFromSourceSince is null &&
                                                                !(s.PendingSourceSince > now - Provisioning.PurchasedSubscriptions.ListingGrace)))
                {
                    missing.MissingFromSourceSince = now;
                    updated++;
                }

                await db.SaveChangesAsync(ct);
                db.ChangeTracker.Clear();
            }
        }

        return new SyncCounts(read, created, updated, failed, errors.Count == 0 ? null : Truncate(string.Join("; ", errors)));
    }

    public async Task<SyncCounts> SyncProductsAsync(AppDbContext db, string correlationId, CancellationToken ct)
    {
        int read = 0, created = 0, updated = 0;
        var now = clock.GetUtcNow();

        foreach (var country in options.Value.CatalogCountries)
        {
            foreach (var view in options.Value.CatalogTargetViews)
            {
                var cc = country.ToUpperInvariant();
                var local = await db.PartnerCenterProducts
                    .Where(p => p.Country == cc && p.TargetView == view)
                    .ToDictionaryAsync(p => p.ProductId, ct);

                await foreach (var pc in client.GetProductsAsync(cc, view, correlationId, ct))
                {
                    read++;
                    if (!local.TryGetValue(pc.Id, out var product))
                    {
                        product = new PartnerCenterProduct { ProductId = pc.Id, Country = cc, TargetView = view };
                        db.PartnerCenterProducts.Add(product);
                        local[pc.Id] = product;
                        created++;
                    }
                    else if (product.Title != pc.Title || product.Description != pc.Description ||
                             product.ProductType != pc.ProductType?.Id || product.PublisherName != pc.PublisherName)
                    {
                        updated++;
                    }

                    product.Title = Clip(pc.Title, 512);
                    product.Description = Clip(pc.Description, 4000);
                    product.ProductType = pc.ProductType?.Id;
                    product.PublisherName = pc.PublisherName;
                    product.LastSyncedAt = now;
                }

                await db.SaveChangesAsync(ct);
                db.ChangeTracker.Clear();
            }
        }

        return new SyncCounts(read, created, updated, 0);
    }

    /// <summary>Copies source fields; returns true when any business field changed.</summary>
    private static bool Apply(CustomerSubscription s, PcSubscription pc)
    {
        var changed =
            s.OfferId != pc.OfferId || s.OfferName != pc.OfferName || s.FriendlyName != pc.FriendlyName ||
            s.ProductType != pc.ProductType?.Id || s.Quantity != pc.Quantity || s.UnitType != pc.UnitType ||
            s.Status != pc.Status || s.BillingCycle != pc.BillingCycle || s.TermDuration != pc.TermDuration ||
            s.AutoRenewEnabled != pc.AutoRenewEnabled || s.IsTrial != pc.IsTrial ||
            s.EffectiveStartDate != pc.EffectiveStartDate || s.CommitmentEndDate != pc.CommitmentEndDate ||
            s.CancellationAllowedUntilDate != (pc.CancellationAllowedUntilDate ?? FallbackCancelUntil(s)) ||
            s.MissingFromSourceSince is not null || s.PendingSourceSince is not null;

        s.OfferId = pc.OfferId;
        s.OfferName = Clip(pc.OfferName, 256);
        s.FriendlyName = Clip(pc.FriendlyName, 256);
        s.ProductType = pc.ProductType?.Id;
        s.Quantity = pc.Quantity;
        s.UnitType = pc.UnitType;
        s.Status = pc.Status;
        s.BillingCycle = pc.BillingCycle;
        s.TermDuration = pc.TermDuration;
        s.AutoRenewEnabled = pc.AutoRenewEnabled;
        s.IsTrial = pc.IsTrial;
        s.EffectiveStartDate = pc.EffectiveStartDate;
        s.CommitmentEndDate = pc.CommitmentEndDate;
        // Partner Center's date is the source of truth; for a portal purchase without it, purchase + 168 h.
        s.CancellationAllowedUntilDate = pc.CancellationAllowedUntilDate ?? FallbackCancelUntil(s);
        s.PartnerCenterOrderId = pc.OrderId ?? s.PartnerCenterOrderId;
        s.MissingFromSourceSince = null;
        s.PendingSourceSince = null;
        return changed;
    }

    private static DateTimeOffset? FallbackCancelUntil(CustomerSubscription s) =>
        s.IsTermBased ? s.PurchasedAt?.Add(CustomerSubscription.NceCancellationWindow) : null;

    private static string? Clip(string? value, int max) => value is { Length: var l } && l > max ? value[..max] : value;

    private static string Truncate(string value) => value.Length > 2000 ? value[..2000] : value;
}
