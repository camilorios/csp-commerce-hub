using System.Globalization;
using System.Text.Json.Nodes;
using CspCommerce.Api.Domain;
using CspCommerce.Api.PartnerCenter;
using CspCommerce.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Provisioning;

/// <summary>
/// Subscriptions bought through the portal appear in "Mis suscripciones" as soon as Partner Center confirms the purchase
/// (SUBS-NEW-01). Until then the subscription list only came from the Partner Center sync, which is started by hand and
/// which Microsoft feeds with a delay of up to 4 hours after activation, so a successful purchase was invisible to the
/// customer. The purchase is recorded from the order data (pending listing) and reconciled with the real subscription
/// (the <c>subscriptionId</c> of the checkout, or the Partner Center order) when Partner Center lists or returns it.
/// </summary>
public static class PurchasedSubscriptions
{
    /// <summary>How long a recorded purchase is kept as "syncing" before a sync that still does not list it marks it missing.</summary>
    public static readonly TimeSpan ListingGrace = TimeSpan.FromHours(24);

    /// <summary>
    /// Records (or updates) the local subscription of a purchase that Partner Center confirmed. Idempotent per order line.
    /// <paramref name="live"/> is the subscription resource when Partner Center already returns it; its
    /// <c>cancellationAllowedUntilDate</c> is the source of truth for the cancellation window.
    /// </summary>
    public static async Task<CustomerSubscription> RecordAsync(
        AppDbContext db, Order order, OrderLine line, CatalogItem item, string? partnerCenterOrderId, string? subscriptionId,
        JsonObject? live, DateTimeOffset now, CancellationToken ct)
    {
        var key = string.IsNullOrWhiteSpace(subscriptionId)
            ? $"{CustomerSubscription.PlaceholderIdPrefix}{partnerCenterOrderId ?? line.Id.ToString()}"
            : subscriptionId;
        var sub = await db.CustomerSubscriptions.FirstOrDefaultAsync(s => s.SourceOrderLineId == line.Id, ct)
            // A sync may have listed it first (the real ID is unique): adopt that row instead of inserting a duplicate.
            ?? await db.CustomerSubscriptions.FirstOrDefaultAsync(s => s.PartnerCenterSubscriptionId == key, ct);
        if (sub is null)
        {
            sub = new CustomerSubscription
            {
                OrganizationId = order.OrganizationId,
                PartnerCenterSubscriptionId = key,
                OfferId = $"{item.PartnerCenterProductId}:{item.PartnerCenterSkuId}:{item.PartnerCenterAvailabilityId}",
                OfferName = Clip(item.Name),
                FriendlyName = Clip(item.Name),
                ProductType = "OnlineServicesNCE",
                Quantity = line.Quantity,
                UnitType = "Licenses",
                Status = "active",
                BillingCycle = item.BillingCycle,
                TermDuration = item.TermDuration,
                AutoRenewEnabled = true,
                EffectiveStartDate = now,
                CommitmentEndDate = CommitmentEnd(now, item.TermDuration),
                LastSyncedAt = now,
                PendingSourceSince = now,
            };
            db.CustomerSubscriptions.Add(sub);
        }
        else if (sub.HasPlaceholderId && !string.IsNullOrWhiteSpace(subscriptionId))
        {
            sub.PartnerCenterSubscriptionId = subscriptionId;
        }

        sub.SourceOrderId = order.Id;
        sub.SourceOrderLineId = line.Id;
        sub.PartnerCenterOrderId = partnerCenterOrderId ?? sub.PartnerCenterOrderId;
        sub.PurchasedAt ??= now;
        if (live is not null)
        {
            ApplyLive(sub, live, now);
        }
        sub.CancellationAllowedUntilDate ??= sub.PurchasedAt.Value.Add(CustomerSubscription.NceCancellationWindow);
        return sub;
    }

    /// <summary>
    /// Copies the fields of a live subscription resource (GET by ID) and clears the pending state: Partner Center knows
    /// the subscription even if its list does not show it yet.
    /// </summary>
    public static void ApplyLive(CustomerSubscription sub, JsonObject resource, DateTimeOffset now)
    {
        sub.Status = resource["status"]?.GetValue<string>() ?? sub.Status;
        sub.Quantity = resource["quantity"]?.GetValue<int>() ?? sub.Quantity;
        sub.OfferName = Clip(resource["offerName"]?.GetValue<string>()) ?? sub.OfferName;
        sub.FriendlyName = Clip(resource["friendlyName"]?.GetValue<string>()) ?? sub.FriendlyName;
        sub.BillingCycle = resource["billingCycle"]?.GetValue<string>() ?? sub.BillingCycle;
        sub.TermDuration = resource["termDuration"]?.GetValue<string>() ?? sub.TermDuration;
        sub.CommitmentEndDate = Date(resource["commitmentEndDate"]) ?? sub.CommitmentEndDate;
        sub.EffectiveStartDate = Date(resource["effectiveStartDate"]) ?? sub.EffectiveStartDate;
        sub.CancellationAllowedUntilDate = Date(resource["cancellationAllowedUntilDate"]) ?? sub.CancellationAllowedUntilDate;
        sub.LastSyncedAt = now;
        sub.PendingSourceSince = null;
        sub.MissingFromSourceSince = null;
    }

    /// <summary>
    /// Confirms purchases still waiting for Partner Center by reading each one by ID (read-only). Purchases without an
    /// ID yet are left to the subscription sync, which matches them by Partner Center order. Returns how many were confirmed.
    /// </summary>
    public static async Task<int> ConfirmPendingAsync(AppDbContext db, IPartnerCenterClient client, DateTimeOffset now, ILogger logger, CancellationToken ct)
    {
        var pending = await db.CustomerSubscriptions
            .Where(s => s.PendingSourceSince != null && !s.PartnerCenterSubscriptionId.StartsWith(CustomerSubscription.PlaceholderIdPrefix))
            .ToListAsync(ct);
        var tenants = await db.Organizations.AsNoTracking().Where(o => o.PartnerCenterTenantId != null)
            .ToDictionaryAsync(o => o.Id, o => o.PartnerCenterTenantId!.Value, ct);
        var confirmed = 0;
        foreach (var sub in pending)
        {
            if (!tenants.TryGetValue(sub.OrganizationId, out var tenant))
            {
                continue;
            }
            try
            {
                ApplyLive(sub, await client.GetSubscriptionResourceAsync(tenant, sub.PartnerCenterSubscriptionId, $"confirm-{sub.Id}", ct), now);
                confirmed++;
            }
            catch (PartnerCenterException ex)
            {
                // 404 while Microsoft finishes the activation: try again on the next pass.
                logger.LogInformation("Purchased subscription {SubscriptionId} not readable yet: HTTP {Status}", sub.Id, ex.StatusCode);
            }
        }
        await db.SaveChangesAsync(ct);
        return confirmed;
    }

    /// <summary>End of the first term from the purchase date, until Partner Center gives the real one.</summary>
    internal static DateTimeOffset? CommitmentEnd(DateTimeOffset start, string? term) => term?.ToUpperInvariant() switch
    {
        "P1M" => start.AddMonths(1),
        "P1Y" => start.AddYears(1),
        "P3Y" => start.AddYears(3),
        _ => null,
    };

    private static DateTimeOffset? Date(JsonNode? node) =>
        node?.GetValue<string>() is { Length: > 0 } text
            ? DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal)
            : null;

    private static string? Clip(string? value) => value is { Length: > 256 } ? value[..256] : value;
}

/// <summary>
/// Periodically confirms purchases that Partner Center has not listed yet (SUBS-NEW-01), so the "syncing" badge clears
/// without waiting for a manual subscription sync. Read-only: it only GETs subscriptions by ID.
/// </summary>
public sealed class PendingSubscriptionWorker(
    IServiceScopeFactory scopes,
    Microsoft.Extensions.Options.IOptions<PartnerCenterOptions> options,
    TimeProvider clock,
    ILogger<PendingSubscriptionWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
        {
            return;
        }
        using var timer = new PeriodicTimer(options.Value.PendingSubscriptionCheckInterval, clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                using var scope = scopes.CreateScope();
                var dbOptions = scope.ServiceProvider.GetRequiredService<DbContextOptions<AppDbContext>>();
                await using var db = new AppDbContext(dbOptions, new Security.SystemActor("pending-subscriptions"), clock);
                var client = scope.ServiceProvider.GetRequiredService<IPartnerCenterClient>();
                await PurchasedSubscriptions.ConfirmPendingAsync(db, client, clock.GetUtcNow(), logger, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Confirming purchased subscriptions failed; retrying on the next pass");
            }
        }
    }
}
