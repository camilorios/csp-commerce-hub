using CspCommerce.Api.Domain;
using CspCommerce.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.Marketplace;

public sealed class MarketplaceOptions
{
    public const string Section = "Marketplace";

    /// <summary>
    /// Optional local display currency (ISO 4217), e.g. COP. Empty means USD only (Guatemala operates in USD):
    /// no conversion is shown and exchange rates cannot be recorded.
    /// </summary>
    public string? LocalCurrency { get; set; }
}

/// <summary>A price in USD, plus its local-currency equivalent when a local currency and a current rate exist.</summary>
public sealed record PriceQuote(decimal UnitPriceUsd, string? LocalCurrency, decimal? UnitPriceLocal, decimal? ExchangeRate, DateOnly? ExchangeRateDate);

/// <summary>Pure pricing rules; persistence lookups live in <see cref="PricingService"/>.</summary>
public static class Pricing
{
    public const string BaseCurrency = "USD";

    // Currencies quoted without minor units in practice.
    private static readonly HashSet<string> WholeUnitCurrencies = ["COP", "CLP", "PYG", "JPY"];

    public static decimal UnitPriceUsd(CatalogItem item, CustomerPrice? customerPrice)
    {
        // MANAGED-01: a percentage plan has no unit price; its amount is calculated in the monthly statement of account.
        if (item.IsPercentPriced)
        {
            return 0m;
        }
        if (customerPrice?.FixedUnitPriceUsd is { } fixedPrice)
        {
            return decimal.Round(fixedPrice, 2, MidpointRounding.AwayFromZero);
        }
        if (customerPrice?.MarginPercent is null && item.FixedListPriceUsd is { } listPrice)
        {
            return decimal.Round(listPrice, 2, MidpointRounding.AwayFromZero);
        }
        var margin = customerPrice?.MarginPercent ?? item.DefaultMarginPercent;
        return decimal.Round(item.CostUsd * (1 + margin / 100m), 2, MidpointRounding.AwayFromZero);
    }

    public static decimal ToLocal(decimal usd, ExchangeRate rate) =>
        decimal.Round(usd * rate.Rate, WholeUnitCurrencies.Contains(rate.ToCurrency) ? 0 : 2, MidpointRounding.AwayFromZero);

    public static PriceQuote Quote(CatalogItem item, CustomerPrice? customerPrice, ExchangeRate? rate)
    {
        var usd = UnitPriceUsd(item, customerPrice);
        return rate is null
            ? new PriceQuote(usd, null, null, null, null)
            : new PriceQuote(usd, rate.ToCurrency, ToLocal(usd, rate), rate.Rate, rate.EffectiveDate);
    }

    public static string? NormalizeCurrency(string? code) =>
        string.IsNullOrWhiteSpace(code) ? null : code.Trim().ToUpperInvariant();
}

public sealed class PricingService(AppDbContext db, TimeProvider clock, IOptions<MarketplaceOptions> options)
{
    public string? LocalCurrency => Pricing.NormalizeCurrency(options.Value.LocalCurrency);

    /// <summary>Latest USD→local rate effective on or before today; null when operating in USD only.</summary>
    public async Task<ExchangeRate?> CurrentLocalRateAsync(CancellationToken ct)
    {
        if (LocalCurrency is not { } local)
        {
            return null;
        }
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        return await db.ExchangeRates.AsNoTracking()
            .Where(r => r.FromCurrency == Pricing.BaseCurrency && r.ToCurrency == local && r.EffectiveDate <= today)
            .OrderByDescending(r => r.EffectiveDate)
            .FirstOrDefaultAsync(ct);
    }

    /// <summary>Published items this organization may see: everything published to all, plus its own audience.</summary>
    public IQueryable<CatalogItem> VisibleItems(Guid organizationId) =>
        db.CatalogItems.Where(i => i.IsPublished && i.UnavailableSince == null &&
            (i.PublishToAllCustomers || db.CatalogItemAudiences.Any(a => a.CatalogItemId == i.Id && a.OrganizationId == organizationId)));

    public async Task<Dictionary<Guid, CustomerPrice>> CustomerPricesAsync(Guid organizationId, CancellationToken ct) =>
        await db.CustomerPrices.AsNoTracking()
            .Where(p => p.OrganizationId == organizationId)
            .ToDictionaryAsync(p => p.CatalogItemId, ct);
}
