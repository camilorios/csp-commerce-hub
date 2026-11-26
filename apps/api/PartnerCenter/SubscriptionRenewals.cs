using CspCommerce.Api.Domain;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.PartnerCenter;

/// <summary>
/// RENEWALS-30D-01: one subscription whose term ends inside the window. <see cref="AutoRenewEnabled"/> false means it ends
/// on <see cref="EndDate"/> instead of renewing. <see cref="EstimatedAmountUsd"/> is the customer's price per unit for the
/// mapped catalog item × quantity, per <see cref="BillingCycle"/>; null when the offer is not mapped or is percentage-priced.
/// </summary>
public sealed record RenewalDto(
    Guid SubscriptionId, Guid OrganizationId, string OrganizationName, string? OfferId, string? OfferName, string? FriendlyName,
    string? ProductType, int Quantity, DateTimeOffset EndDate, string? BillingCycle, string? TermDuration, bool AutoRenewEnabled,
    bool IsTrial, string? Status, decimal? UnitPriceUsd, decimal? EstimatedAmountUsd);

/// <summary>RENEWALS-30D-01: subscriptions renewing or ending between <see cref="From"/> and <see cref="To"/>, soonest first.</summary>
public sealed record RenewalsDto(int Days, DateTimeOffset From, DateTimeOffset To, int Renewing, int Ending, IReadOnlyList<RenewalDto> Items);

public static class SubscriptionRenewals
{
    public const int DefaultDays = 30;
    public const int MaxDays = 90;

    public static IEndpointRouteBuilder MapSubscriptionRenewalEndpoints(this IEndpointRouteBuilder app)
    {
        // Partner console only, like the other cross-customer reads (GET /api/v1/orders).
        app.MapGet("/api/v1/subscriptions/renewals", ListAsync).Produces<RenewalsDto>().WithTags("Subscriptions")
            .RequireAuthorization(Policies.PartnerStaff);
        return app;
    }

    /// <summary>
    /// Derived from the synced subscriptions (no new table): live in Partner Center (not missing from the last sync), active,
    /// with a commitment end date inside [now, now + days]. The query filters and Row-Level Security apply as everywhere else
    /// (partner staff see every organization), so nothing here bypasses tenant isolation.
    /// </summary>
    private static async Task<IResult> ListAsync(
        AppDbContext db, TimeProvider clock, int days = DefaultDays, Guid? organizationId = null, CancellationToken ct = default)
    {
        if (days is < 1 or > MaxDays)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["days"] = [$"Use a value between 1 and {MaxDays}."] });
        }
        var from = clock.GetUtcNow();
        var to = from.AddDays(days);

        var query = db.CustomerSubscriptions.AsNoTracking()
            .Where(s => s.MissingFromSourceSince == null && s.CommitmentEndDate != null);
        if (organizationId is { } org)
        {
            query = query.Where(s => s.OrganizationId == org);
        }
        // SQLite (local tests) cannot compare DateTimeOffset, so the window is applied in memory there; PostgreSQL filters.
        if (db.Database.IsNpgsql())
        {
            query = query.Where(s => s.CommitmentEndDate >= from && s.CommitmentEndDate <= to);
        }
        var subs = (await query.ToListAsync(ct))
            .Where(s => s.CommitmentEndDate >= from && s.CommitmentEndDate <= to)
            .Where(s => string.Equals(s.Status, "active", StringComparison.OrdinalIgnoreCase))
            .ToList();

        var orgIds = subs.Select(s => s.OrganizationId).Distinct().ToList();
        var names = orgIds.Count == 0 ? []
            : await db.Organizations.AsNoTracking().Where(o => orgIds.Contains(o.Id)).ToDictionaryAsync(o => o.Id, o => o.Name, ct);
        var productIds = subs.Select(s => s.OfferId?.Split(':')[0]).Where(p => p is not null).Distinct().ToList();
        var catalog = productIds.Count == 0 ? Enumerable.Empty<CatalogItem>().ToLookup(i => (i.PartnerCenterProductId, i.PartnerCenterSkuId))
            : (await db.CatalogItems.AsNoTracking().Where(i => productIds.Contains(i.PartnerCenterProductId)).ToListAsync(ct))
                .ToLookup(i => (i.PartnerCenterProductId, i.PartnerCenterSkuId));
        var prices = orgIds.Count == 0 ? []
            : (await db.CustomerPrices.AsNoTracking().Where(p => orgIds.Contains(p.OrganizationId)).ToListAsync(ct))
                .ToDictionary(p => (p.OrganizationId, p.CatalogItemId));

        var items = subs.Select(s =>
        {
            var parts = s.OfferId?.Split(':') ?? [];
            var item = parts.Length >= 2
                ? Billing.Rebilling.ResolveItem(catalog[(parts[0], parts[1])].ToList(), parts.Length > 2 ? parts[2] : null, s.TermDuration, s.BillingCycle)
                : null;
            decimal? unit = item is null || item.IsPercentPriced ? null
                : Marketplace.Pricing.UnitPriceUsd(item, prices.GetValueOrDefault((s.OrganizationId, item.Id)));
            return new RenewalDto(s.Id, s.OrganizationId, names.GetValueOrDefault(s.OrganizationId) ?? "—", s.OfferId, s.OfferName,
                s.FriendlyName, s.ProductType, s.Quantity, s.CommitmentEndDate!.Value, s.BillingCycle, s.TermDuration, s.AutoRenewEnabled,
                s.IsTrial, s.Status, unit, unit is { } u ? decimal.Round(u * s.Quantity, 2, MidpointRounding.AwayFromZero) : null);
        })
            .OrderBy(r => r.EndDate).ThenBy(r => r.OrganizationName, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.OfferName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return Results.Ok(new RenewalsDto(days, from, to, items.Count(i => i.AutoRenewEnabled), items.Count(i => !i.AutoRenewEnabled), items));
    }
}
