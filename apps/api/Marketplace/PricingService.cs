using CspCommerce.Api.Domain;
using CspCommerce.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Marketplace;

public sealed record PriceQuote(decimal UnitPriceUsd, decimal? UnitPriceCop, decimal? ExchangeRate, DateOnly? ExchangeRateDate);

/// <summary>Pure pricing rules; persistence lookups live in <see cref="PricingService"/>.</summary>
public static class Pricing
{
    public const string BaseCurrency = "USD";
    public const string LocalCurrency = "COP";

    public static decimal UnitPriceUsd(CatalogItem item, CustomerPrice? customerPrice)
    {
        if (customerPrice?.FixedUnitPriceUsd is { } fixedPrice)
        {
            return decimal.Round(fixedPrice, 2, MidpointRounding.AwayFromZero);
        }
        var margin = customerPrice?.MarginPercent ?? item.DefaultMarginPercent;
        return decimal.Round(item.CostUsd * (1 + margin / 100m), 2, MidpointRounding.AwayFromZero);
    }

    /// <summary>COP has no minor unit in practice; amounts are rounded to whole pesos.</summary>
    public static decimal ToCop(decimal usd, decimal rate) =>
        decimal.Round(usd * rate, 0, MidpointRounding.AwayFromZero);

    public static PriceQuote Quote(CatalogItem item, CustomerPrice? customerPrice, ExchangeRate? rate)
    {
        var usd = UnitPriceUsd(item, customerPrice);
        return rate is null
            ? new PriceQuote(usd, null, null, null)
            : new PriceQuote(usd, ToCop(usd, rate.Rate), rate.Rate, rate.EffectiveDate);
    }
}

public sealed class PricingService(AppDbContext db, TimeProvider clock)
{
    public async Task<ExchangeRate?> CurrentUsdCopRateAsync(CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        return await db.ExchangeRates.AsNoTracking()
            .Where(r => r.FromCurrency == Pricing.BaseCurrency && r.ToCurrency == Pricing.LocalCurrency && r.EffectiveDate <= today)
            .OrderByDescending(r => r.EffectiveDate)
            .FirstOrDefaultAsync(ct);
    }

    public async Task<Dictionary<Guid, CustomerPrice>> CustomerPricesAsync(Guid organizationId, CancellationToken ct) =>
        await db.CustomerPrices.AsNoTracking()
            .Where(p => p.OrganizationId == organizationId)
            .ToDictionaryAsync(p => p.CatalogItemId, ct);
}
