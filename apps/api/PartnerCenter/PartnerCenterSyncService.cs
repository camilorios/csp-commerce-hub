using System.Text.Json.Nodes;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.PartnerCenter;

public sealed record SyncCounts(int Read, int Created, int Updated, int Failed, string? Error = null);

/// <summary>Which customers a subscription sync reads (SYNC-ONLINE-01).</summary>
/// <param name="Confirmer">CHANGELOG-APPLIED-01: the process the change log names when this sync confirms a portal write.</param>
public sealed record SubscriptionSyncTarget(Guid? OrganizationId = null, bool ActiveTenantsOnly = false, ChangeSource Confirmer = ChangeSource.PartnerCenterSync)
{
    public static readonly SubscriptionSyncTarget All = new();

    public static SubscriptionSyncTarget Organization(Guid organizationId, ChangeSource confirmer = ChangeSource.PartnerCenterSync) =>
        new(organizationId, Confirmer: confirmer);
}

/// <summary>A customer as the subscription sync sees it.</summary>
public sealed record SyncedOrganization(Guid Id, Guid TenantId, string? Name);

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
        var now = clock.GetUtcNow();
        // PLAN-TAGS-01: the tags each customer has in Partner Center (null = the response did not carry them).
        var tagsByTenant = new Dictionary<Guid, List<string>?>();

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
            tagsByTenant[tenantId] = customer.Tags;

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
        await StoreTagsAsync(db, existing, tagsByTenant, correlationId, now, ct);
        return new SyncCounts(read, created, updated, failed);
    }

    /// <summary>
    /// PLAN-TAGS-01: records the tags of each customer as read. When the list carries no tags at all (as portal-soporte saw),
    /// each customer is read on its own (<see cref="PartnerCenterOptions.CustomerTagsReadParallelism"/> at a time, only the
    /// customers of <see cref="PartnerCenterOptions.SubscriptionSyncTenantIds"/> when it is set); a customer
    /// whose tags cannot be read keeps the previous value, so nothing is reconciled from a failed read.
    /// </summary>
    private async Task StoreTagsAsync(
        AppDbContext db, Dictionary<Guid, Organization> orgs, Dictionary<Guid, List<string>?> tagsByTenant, string correlationId, DateTimeOffset now,
        CancellationToken ct)
    {
        if (tagsByTenant.Count > 0 && tagsByTenant.Values.All(t => t is null) && options.Value.CustomerTagsReadParallelism > 0)
        {
            var read = new System.Collections.Concurrent.ConcurrentDictionary<Guid, List<string>?>();
            // The per-customer allowlist of the subscription sync also limits these per-customer reads.
            var tenants = tagsByTenant.Keys.ToList();
            if (options.Value.SubscriptionSyncTenantIds is { Length: > 0 } allowlist)
            {
                var allowed = allowlist.Select(Guid.Parse).ToHashSet();
                tenants = tenants.Where(allowed.Contains).ToList();
            }
            await Parallel.ForEachAsync(tenants,
                new ParallelOptions { MaxDegreeOfParallelism = options.Value.CustomerTagsReadParallelism, CancellationToken = ct }, async (tenant, token) =>
                {
                    try
                    {
                        read[tenant] = (await client.GetCustomerAsync(tenant, correlationId, token))?.Tags;
                    }
                    catch (Exception ex) when (ex is PartnerCenterException or HttpRequestException)
                    {
                        logger.LogWarning("Could not read the tags of a Partner Center customer: {Error}", ex.GetType().Name);
                    }
                });
            foreach (var (tenant, tags) in read)
            {
                tagsByTenant[tenant] = tags;
            }
        }
        var changed = false;
        foreach (var (tenant, tags) in tagsByTenant)
        {
            if (tags is null || !orgs.TryGetValue(tenant, out var org))
            {
                continue;
            }
            var stored = Marketplace.PlanTagParser.Join(tags);
            if (org.PartnerCenterTags != stored)
            {
                org.PartnerCenterTags = stored;
                org.PartnerCenterTagsChangedAt = now;
                changed = true;
            }
        }
        if (changed)
        {
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>Every Partner Center-linked customer (limited by <see cref="PartnerCenterOptions.SubscriptionSyncTenantIds"/>), as the console's manual sync.</summary>
    public Task<SyncCounts> SyncSubscriptionsAsync(AppDbContext db, string correlationId, CancellationToken ct) =>
        SyncSubscriptionsAsync(db, correlationId, SubscriptionSyncTarget.All, ct);

    /// <summary>
    /// Mirrors the subscriptions of the customers in <paramref name="target"/>: everyone, the customers with portal
    /// activity (scheduled sync, SYNC-ONLINE-01) or one organization (the customer's "Actualizar"). The allowlist
    /// <see cref="PartnerCenterOptions.SubscriptionSyncTenantIds"/> always applies.
    /// </summary>
    public async Task<SyncCounts> SyncSubscriptionsAsync(AppDbContext db, string correlationId, SubscriptionSyncTarget target, CancellationToken ct)
    {
        int read = 0, created = 0, updated = 0, failed = 0;
        var errors = new List<string>();
        var now = clock.GetUtcNow();

        var query = db.Organizations.AsNoTracking().Where(o => o.PartnerCenterTenantId != null);
        if (target.OrganizationId is { } only)
        {
            query = query.Where(o => o.Id == only);
        }
        if (target.ActiveTenantsOnly)
        {
            // Portal activity: the customer has at least one member who can use the self-service portal.
            query = query.Where(o => db.OrganizationMemberships.Any(m => m.OrganizationId == o.Id));
        }
        var orgs = await query
            .Select(o => new SyncedOrganization(o.Id, o.PartnerCenterTenantId!.Value, o.Name))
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

                try
                {
                    var counts = await UpsertOrganizationAsync(db, org, items!, now, correlationId, target.Confirmer, ct);
                    read += counts.Read;
                    created += counts.Created;
                    updated += counts.Updated;
                }
                catch (DbUpdateException ex)
                {
                    // SYNC-ONLINE-01: another writer (a read after a write, the reconciler, another run) changed the same rows
                    // at the same time. This customer is skipped; the next run converges.
                    failed++;
                    errors.Add($"org {org.Id}: concurrent update");
                    logger.LogWarning("Subscription sync of organization {OrganizationId} hit a concurrent update ({Error}); the next run converges",
                        org.Id, ex.GetType().Name);
                }
                db.ChangeTracker.Clear();
            }
        }

        return new SyncCounts(read, created, updated, failed, errors.Count == 0 ? null : Truncate(string.Join("; ", errors)));
    }

    /// <summary>One customer's subscriptions: upserts what Partner Center lists and marks what it no longer lists.</summary>
    private async Task<SyncCounts> UpsertOrganizationAsync(
        AppDbContext db, SyncedOrganization org, List<PcSubscription> items, DateTimeOffset now, string correlationId, ChangeSource confirmer,
        CancellationToken ct)
    {
        int read = 0, created = 0, updated = 0;
        var local = await db.CustomerSubscriptions
            .Where(s => s.OrganizationId == org.Id)
            .ToDictionaryAsync(s => s.PartnerCenterSubscriptionId, ct);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Purchases recorded before Partner Center returned their subscription ID (SUBS-NEW-01), by PC order.
        var placeholders = local.Values.Where(s => s.HasPlaceholderId && s.PartnerCenterOrderId is not null)
            .GroupBy(s => s.PartnerCenterOrderId!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        // SYNC-ONLINE-01: results of the portal's own writes still being confirmed are not "changes detected in Partner Center".
        var expected = await ChangeLog.ExpectedResultsAsync(db, org.Id, now, options.Value.OnlineSync.LateConfirmationWindow, ct);
        // Subscriptions whose values this run read from Microsoft (listed, or read by ID): only those can confirm a write.
        var readFromSource = new HashSet<CustomerSubscription>();
        foreach (var pc in items)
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
            else
            {
                var before = (sub.Quantity, sub.Status, sub.PendingSourceSince);
                if (Apply(sub, pc))
                {
                    updated++;
                    // A purchase still being listed is not a change made in Partner Center.
                    if (before.PendingSourceSince is null && !expected.Matches(sub))
                    {
                        ChangeLog.AddDetected(db, org, sub, before.Quantity, before.Status, now, correlationId, confirmer);
                    }
                }
            }
            sub.LastSyncedAt = now;
            readFromSource.Add(sub);
        }

        // QTY-REJECT-01: a subscription the list does not show is not "cancelled" because of that. Microsoft's list lags (a
        // new NCE subscription can take hours to appear), so each one is read by ID first: Partner Center's own answer wins
        // (an active subscription stays or comes back active with its quantity; one it reports deleted mirrors deleted), and
        // only a 404 marks it missing. When the read fails for any other reason nothing is changed. Only this organization's
        // rows are ever considered (a partial sync never touches subscriptions outside its scope).
        var absent = local.Values.Where(s => !seen.Contains(s.PartnerCenterSubscriptionId) &&
                                             !(s.PendingSourceSince > now - Provisioning.PurchasedSubscriptions.ListingGrace))
            .OrderBy(s => s.MissingFromSourceSince is null ? 0 : 1).ToList();
        var checkedById = 0;
        foreach (var missing in absent)
        {
            if (missing.HasPlaceholderId)
            {
                // Never returned an ID and still not listed after the grace: nothing to read by ID.
                if (missing.MissingFromSourceSince is null)
                {
                    missing.MissingFromSourceSince = now;
                    updated++;
                }
                continue;
            }
            if (checkedById++ >= MaxAbsentReadsPerOrganization)
            {
                // Left as they are; the next run reads them.
                continue;
            }
            switch (await ReadAbsentAsync(org.TenantId, missing.PartnerCenterSubscriptionId, correlationId, ct))
            {
                case { Resource: { } resource }:
                    readFromSource.Add(missing);
                    var before = (missing.Quantity, missing.Status, missing.MissingFromSourceSince);
                    if (ApplyResource(missing, resource, now))
                    {
                        updated++;
                        if (!expected.Matches(missing))
                        {
                            ChangeLog.AddDetected(db, org, missing, before.Quantity, before.Status, now, correlationId, confirmer);
                        }
                        if (before.MissingFromSourceSince is not null)
                        {
                            logger.LogInformation("Subscription {SubscriptionId} was marked missing but Partner Center returns it ({Status}); restored",
                                missing.Id, missing.Status);
                        }
                    }
                    break;
                case { NotFound: true } when missing.MissingFromSourceSince is null:
                    missing.MissingFromSourceSince = now;
                    ChangeLog.AddMissing(db, org, missing, now, correlationId, confirmer);
                    updated++;
                    break;
            }
        }

        await db.SaveChangesAsync(ct);

        // CHANGELOG-APPLIED-01: the portal's own writes this read shows in Microsoft are confirmed here too ("Aplicado"),
        // each in its own save so that losing the race to another confirmer (the reconciler, another replica) skips only it.
        foreach (var pending in expected.Pending)
        {
            if (readFromSource.FirstOrDefault(s => s.Id == pending.SubscriptionId) is { } shown && pending.IsShownBy(shown))
            {
                await ConfirmFromSyncAsync(db, pending.OperationId, shown, confirmer, now, ct);
            }
        }
        return new SyncCounts(read, created, updated, 0);
    }

    /// <summary>Settles one portal write a sync saw in Microsoft and adds its "Aplicado" row, unless another process already did.</summary>
    private async Task ConfirmFromSyncAsync(AppDbContext db, Guid operationId, CustomerSubscription sub, ChangeSource confirmer, DateTimeOffset now, CancellationToken ct)
    {
        try
        {
            var op = await db.ProvisioningOperations.FirstOrDefaultAsync(p => p.Id == operationId, ct);
            var line = op is null ? null : await db.OrderLines.FirstOrDefaultAsync(l => l.Id == op.OrderLineId, ct);
            if (op is null || line is null || !await ChangeLog.ConfirmAppliedAsync(db, op, line, sub, confirmer, now, ct))
            {
                return;
            }
            await db.SaveChangesAsync(ct);
            logger.LogInformation("Subscription sync confirmed provisioning operation {OperationId} in Partner Center", operationId);
        }
        catch (DbUpdateException ex)
        {
            // Another confirmer settled it first (concurrency stamp or the unique "Aplicado" key): its row stands.
            logger.LogInformation("Provisioning operation {OperationId} was confirmed by another process ({Error})", operationId, ex.GetType().Name);
            foreach (var entry in db.ChangeTracker.Entries().Where(e => e.Entity is ProvisioningOperation || e.Entity is SubscriptionChangeLogEntry).ToList())
            {
                entry.State = EntityState.Detached;
            }
        }
    }

    /// <summary>How many subscriptions absent from the list one organization's sync reads by ID (the rest wait for the next run).</summary>
    internal const int MaxAbsentReadsPerOrganization = 50;

    private sealed record AbsentRead(JsonObject? Resource, bool NotFound);

    /// <summary>Read-only GET by ID of a subscription the list did not show: the resource, a 404, or unknown (null).</summary>
    private async Task<AbsentRead?> ReadAbsentAsync(Guid tenantId, string subscriptionId, string correlationId, CancellationToken ct)
    {
        try
        {
            return new AbsentRead(await client.GetSubscriptionResourceAsync(tenantId, subscriptionId, correlationId, ct), false);
        }
        catch (PartnerCenterException ex) when (ex.StatusCode == StatusCodes.Status404NotFound)
        {
            return new AbsentRead(null, true);
        }
        catch (Exception ex) when (ex is PartnerCenterException or HttpRequestException or System.Text.Json.JsonException or InvalidOperationException or FormatException)
        {
            logger.LogInformation("Subscription {PartnerCenterSubscriptionId} is not listed and could not be read ({Error}); left unchanged",
                subscriptionId, ex is PartnerCenterException pce ? $"HTTP {pce.StatusCode}" : ex.GetType().Name);
            return null;
        }
    }

    /// <summary>
    /// SYNC-ONLINE-01: reads one subscription from Partner Center by ID (read-only) and copies it onto the local row with
    /// the same mapping as the list sync. The row is changed in memory only: the caller saves it with its own changes
    /// (e.g. the provisioning operation), so the write and its read land together. Never throws for a Partner Center or
    /// network error: it logs and returns false, and the pending reconciler or the periodic sync tries again.
    /// </summary>
    public async Task<bool> RefreshSubscriptionAsync(AppDbContext db, CustomerSubscription sub, Guid tenantId, string correlationId, CancellationToken ct)
    {
        if (sub.HasPlaceholderId)
        {
            return false;
        }
        try
        {
            var resource = await client.GetSubscriptionResourceAsync(tenantId, sub.PartnerCenterSubscriptionId, correlationId, ct);
            ApplyResource(sub, resource, clock.GetUtcNow());
            return true;
        }
        catch (Exception ex) when (ex is PartnerCenterException or HttpRequestException or System.Text.Json.JsonException or InvalidOperationException or FormatException)
        {
            logger.LogInformation("Could not read subscription {SubscriptionId} after a change ({Error}); the reconciler retries",
                sub.Id, ex is PartnerCenterException pce ? $"HTTP {pce.StatusCode}" : ex.GetType().Name);
            return false;
        }
    }

    /// <summary>Copies a subscription resource (GET by ID) with the list sync's mapping. Fields the resource omits keep their local value.</summary>
    public static bool ApplyResource(CustomerSubscription sub, JsonObject resource, DateTimeOffset now)
    {
        var changed = Apply(sub, FromResource(resource, sub));
        sub.LastSyncedAt = now;
        return changed;
    }

    /// <summary>The <see cref="PcSubscription"/> of a resource; anything missing falls back to <paramref name="current"/>.</summary>
    internal static PcSubscription FromResource(JsonObject r, CustomerSubscription current)
    {
        string? Str(string name, string? fallback) => r[name] is JsonValue v && v.TryGetValue<string>(out var x) ? x : fallback;
        bool Bool(string name, bool fallback) => r[name] is JsonValue v && v.TryGetValue<bool>(out var x) ? x : fallback;
        DateTimeOffset? Date(string name, DateTimeOffset? fallback) =>
            Str(name, null) is { Length: > 0 } text &&
            DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var d)
                ? d : fallback;
        var quantity = r["quantity"] is JsonValue q && q.TryGetValue<int>(out var n) ? n : current.Quantity;
        var productType = r["productType"] is JsonObject pt && pt["id"] is JsonValue ptId && ptId.TryGetValue<string>(out var ptText)
            ? ptText : current.ProductType;
        return new PcSubscription(
            Str("id", current.PartnerCenterSubscriptionId)!,
            Str("offerId", current.OfferId),
            Str("offerName", current.OfferName),
            Str("friendlyName", current.FriendlyName),
            productType is null ? null : new PcProductType(productType, null),
            quantity,
            Str("unitType", current.UnitType),
            Str("status", current.Status),
            Str("billingCycle", current.BillingCycle),
            Str("termDuration", current.TermDuration),
            Bool("autoRenewEnabled", current.AutoRenewEnabled),
            Bool("isTrial", current.IsTrial),
            Date("effectiveStartDate", current.EffectiveStartDate),
            Date("commitmentEndDate", current.CommitmentEndDate),
            Date("cancellationAllowedUntilDate", current.CancellationAllowedUntilDate),
            Str("orderId", current.PartnerCenterOrderId));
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

        // PROV-AVAIL-01: the catalog's availabilities are renewed with the products, so purchases never start from a retired ID.
        var availabilities = await RefreshCatalogAvailabilitiesAsync(db, correlationId, ct);
        return new SyncCounts(read + availabilities.Read, created, updated + availabilities.Updated, availabilities.Failed, availabilities.Error);
    }

    /// <summary>
    /// PROV-AVAIL-01: for every Microsoft catalog item mapped to a product and SKU, reads its availabilities (read-only, once per
    /// product and SKU, in the catalog's market) and replaces a stored availability that is no longer the current one for the
    /// item's term and billing cycle. Only <see cref="CatalogItem.PartnerCenterAvailabilityId"/> changes (audited); prices,
    /// margins and publication are untouched. An item without a current availability, or whose read fails, is counted as
    /// failed and named in the run's error; the rest of the catalog is still renewed.
    /// </summary>
    public async Task<SyncCounts> RefreshCatalogAvailabilitiesAsync(AppDbContext db, string correlationId, CancellationToken ct)
    {
        var country = CatalogAvailability.CatalogCountry(options.Value);
        var items = (await db.CatalogItems
                .Where(i => i.Kind != CatalogItemKind.ManagedService && i.PartnerCenterProductId != null && i.PartnerCenterSkuId != null)
                .ToListAsync(ct))
            .Where(CatalogAvailability.CanResolve)
            .ToList();
        int read = 0, updated = 0;
        var problems = new List<string>();
        foreach (var group in items.GroupBy(i => (i.PartnerCenterProductId!.ToUpperInvariant(), i.PartnerCenterSkuId!.ToUpperInvariant())))
        {
            var first = group.First();
            List<PcAvailability> list = [];
            try
            {
                await foreach (var availability in client.GetAvailabilitiesAsync(first.PartnerCenterProductId!, first.PartnerCenterSkuId!, country, correlationId, ct))
                {
                    list.Add(availability);
                }
            }
            catch (Exception ex) when (ex is PartnerCenterException or HttpRequestException or System.Text.Json.JsonException)
            {
                var reason = ex is PartnerCenterException pce ? $"HTTP {pce.StatusCode}{(pce.ErrorCode is { } c ? $" code {c}" : "")}" : ex.GetType().Name;
                logger.LogWarning("Availabilities of {ProductId}:{SkuId} ({Country}) could not be read: {Error}", first.PartnerCenterProductId, first.PartnerCenterSkuId, country, reason);
                problems.AddRange(group.Select(i => $"{i.Sku}: {reason}"));
                continue;
            }
            foreach (var item in group)
            {
                read++;
                var picked = CatalogAvailability.Pick(list, item);
                if (picked is null)
                {
                    logger.LogWarning("Catalog item {ItemId} ({Sku}) has no purchasable availability for {Term}/{Cycle} in {Country}",
                        item.Id, item.Sku, item.TermDuration, item.BillingCycle, country);
                    problems.Add($"{item.Sku}: no availability for {item.TermDuration}/{item.BillingCycle}");
                    continue;
                }
                if (!string.Equals(picked.Id, item.PartnerCenterAvailabilityId, StringComparison.OrdinalIgnoreCase))
                {
                    logger.LogInformation("Catalog item {ItemId} ({Sku}): availability {Old} replaced by the current {New}", item.Id, item.Sku, item.PartnerCenterAvailabilityId, picked.Id);
                    item.PartnerCenterAvailabilityId = picked.Id;
                    updated++;
                }
            }
        }
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // A partner edited an item meanwhile: theirs stands; the next sync (or the purchase itself) renews it.
            logger.LogInformation("A catalog item changed while its availability was renewed; the next sync retries");
            db.ChangeTracker.Clear();
            return new SyncCounts(read, 0, 0, Math.Max(problems.Count, 1), Truncate("Catalog changed during the availability refresh; retry."));
        }
        db.ChangeTracker.Clear();
        return new SyncCounts(read, 0, updated, problems.Count,
            problems.Count == 0 ? null : Truncate($"Availabilities not renewed ({problems.Count}): {string.Join("; ", problems.Take(20))}"));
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
