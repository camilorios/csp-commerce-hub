using CspCommerce.Api.Domain;
using CspCommerce.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Billing;

/// <summary>DIFF-LINE-01: the result of matching one line of Microsoft's invoice against what the portal bills the customer.</summary>
public enum ReconciliationLineStatus
{
    /// <summary>Coincide: Microsoft's quantity is the quantity the customer has in the portal, at a catalog price.</summary>
    Match,

    /// <summary>Diferencia de cantidad: Microsoft bills more (or fewer) licenses than the customer's portal subscription has.</summary>
    QuantityDiff,

    /// <summary>Sin suscripción en portal: the customer is not synced, or the line's subscription is not in the portal.</summary>
    NoSubscription,

    /// <summary>Sin precio: no catalog item maps the charge, so the fallback margin prices it.</summary>
    NoPrice,

    /// <summary>Ajuste: a credit, refund or prorated change (add/remove licenses, cancellation): its quantity is not the subscription's.</summary>
    Adjustment,
}

/// <summary>
/// One line of the Microsoft invoice with what the customer is billed for it. <see cref="DifferenceUsd"/> is Microsoft's
/// cost minus what the customer is billed for it, measured at Microsoft's cost (so a matching line is 0 whatever the
/// margin): positive means the partner pays Microsoft for licenses it does not bill (loses margin).
/// </summary>
public sealed record ReconciliationLineResultDto(
    long Id, Guid? OrganizationId, string? CustomerName, string? ProductName, string? SubscriptionId, string? ChargeType,
    DateTimeOffset? ChargeStartDate, DateTimeOffset? ChargeEndDate,
    decimal MicrosoftQuantity, decimal? CustomerQuantity, decimal MicrosoftCostUsd, decimal? BilledUsd, decimal DifferenceUsd,
    ReconciliationLineStatus Status, string? PricingBasis);

/// <summary>Lines per result; they add up to the invoice's line count.</summary>
public sealed record ReconciliationStatusCounts(int Match, int QuantityDiff, int NoSubscription, int NoPrice, int Adjustment);

/// <summary>BILLING-COUNT-01: open differences of the latest ingested invoice, for the console's sidebar counter.</summary>
public sealed record OpenDifferencesDto(Guid? InvoiceId, string? InvoiceNumber, int UnresolvedLines, decimal UnresolvedDifferenceUsd);

/// <summary>DIFF-LINE-01: per-line reconciliation, computed from data the API already stores (no new columns).</summary>
public static class ReconciliationResults
{
    /// <summary>Lines returned in <see cref="ReconciliationSummaryDto.LineResults"/>; the counts always cover every line.</summary>
    public const int MaxLineResults = 1000;

    /// <summary>Charge types whose quantity is the subscription's full quantity (new commerce reconciliation file).</summary>
    private static readonly string[] FullQuantityChargeTypes = ["new", "renew", "cycleCharge", "convert", "purchase", "cycle"];

    public sealed record Computed(IReadOnlyList<ReconciliationLineResultDto> Lines, ReconciliationStatusCounts Counts, int UnresolvedLines, decimal UnresolvedDifferenceUsd);

    /// <summary>Statuses that still need the partner's action (they block «Revisar márgenes»).</summary>
    public static bool IsUnresolved(ReconciliationLineStatus status) =>
        status is ReconciliationLineStatus.QuantityDiff or ReconciliationLineStatus.NoSubscription or ReconciliationLineStatus.NoPrice;

    /// <summary>A credit, refund or prorated change: its quantity is a delta, not the subscription's quantity.</summary>
    public static bool IsAdjustment(ReconciliationLine line) =>
        line.Subtotal < 0 || !string.IsNullOrWhiteSpace(line.CreditReasonCode) ||
        (!string.IsNullOrWhiteSpace(line.ChargeType) &&
         !FullQuantityChargeTypes.Any(t => string.Equals(t, line.ChargeType.Trim(), StringComparison.OrdinalIgnoreCase)));

    /// <summary>
    /// Pure classification of one line. <paramref name="customerQuantity"/> is the portal subscription's quantity (null
    /// when the line has no subscription in the portal) and <paramref name="unmapped"/> whether no catalog item prices it.
    /// </summary>
    public static (ReconciliationLineStatus Status, decimal DifferenceUsd) Classify(ReconciliationLine line, decimal? customerQuantity, bool unmapped)
    {
        if (IsAdjustment(line))
        {
            return (ReconciliationLineStatus.Adjustment, 0m);
        }
        if (line.OrganizationId is null || customerQuantity is null)
        {
            // Nothing in the portal bills this cost.
            return (ReconciliationLineStatus.NoSubscription, Round(line.Subtotal));
        }
        if (unmapped)
        {
            return (ReconciliationLineStatus.NoPrice, 0m);
        }
        // Azure consumption is metered: its "quantity" is not a license count to compare.
        if (BillingCategories.Classify(line.ProductId, line.ProductName) == StatementLineCategory.License && line.BillableQuantity != customerQuantity)
        {
            var difference = line.BillableQuantity == 0 ? 0m : line.Subtotal * (line.BillableQuantity - customerQuantity.Value) / line.BillableQuantity;
            return (ReconciliationLineStatus.QuantityDiff, Round(difference));
        }
        return (ReconciliationLineStatus.Match, 0m);
    }

    private static decimal Round(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);

    /// <summary>Every line of the invoice classified, most costly differences first.</summary>
    public static async Task<Computed> ComputeAsync(AppDbContext db, Guid invoiceId, decimal fallbackMarginPercent, CancellationToken ct)
    {
        var lines = await db.ReconciliationLines.AsNoTracking().Where(l => l.PartnerInvoiceId == invoiceId).ToListAsync(ct);
        var orgIds = lines.Where(l => l.OrganizationId is not null).Select(l => l.OrganizationId!.Value).Distinct().ToList();
        var subscriptions = (await db.CustomerSubscriptions.AsNoTracking().Where(s => orgIds.Contains(s.OrganizationId))
                .Select(s => new { s.OrganizationId, s.PartnerCenterSubscriptionId, s.Quantity }).ToListAsync(ct))
            .GroupBy(s => (s.OrganizationId, Id: s.PartnerCenterSubscriptionId.ToLowerInvariant()))
            .ToDictionary(g => g.Key, g => g.First().Quantity);
        var items = await db.CatalogItems.AsNoTracking().Where(i => i.PartnerCenterProductId != null).ToListAsync(ct);
        var itemsBySku = items.GroupBy(i => (i.PartnerCenterProductId!, i.PartnerCenterSkuId ?? ""))
            .ToDictionary(g => g.Key, g => (IReadOnlyList<CatalogItem>)g.ToList());
        var prices = (await db.CustomerPrices.AsNoTracking().Where(p => orgIds.Contains(p.OrganizationId)).ToListAsync(ct))
            .GroupBy(p => p.OrganizationId)
            .ToDictionary(g => g.Key, g => (IReadOnlyDictionary<Guid, CustomerPrice>)g.GroupBy(p => p.CatalogItemId).ToDictionary(x => x.Key, x => x.First()));
        var billed = (await db.CustomerStatements.AsNoTracking().Where(s => s.PartnerInvoiceId == invoiceId)
                .SelectMany(s => s.Lines).Where(l => !l.IsDeleted && l.Kind == StatementLineKind.Charge && l.ReconciliationLineId != null)
                .Select(l => new { l.ReconciliationLineId, l.RevenueUsd, l.PricingBasis }).ToListAsync(ct))
            .GroupBy(l => l.ReconciliationLineId!.Value)
            .ToDictionary(g => g.Key, g => (Revenue: g.Sum(x => x.RevenueUsd), Basis: g.First().PricingBasis));
        var noPrices = new Dictionary<Guid, CustomerPrice>();

        var results = new List<ReconciliationLineResultDto>(lines.Count);
        foreach (var l in lines)
        {
            decimal? customerQuantity = l.OrganizationId is { } org && l.SubscriptionId is { Length: > 0 } sub &&
                                        subscriptions.TryGetValue((org, sub.ToLowerInvariant()), out var q) ? q : null;
            // The basis the draft statement used, or the one it would use (same pure rule as the statements).
            string? basis;
            decimal? revenue = null;
            if (billed.TryGetValue(l.Id, out var statementLine))
            {
                basis = statementLine.Basis;
                revenue = statementLine.Revenue;
            }
            else
            {
                basis = l.OrganizationId is { } o
                    ? BillingService.ChargeLine(l, Guid.Empty, itemsBySku, prices.GetValueOrDefault(o) ?? noPrices, fallbackMarginPercent).Line.PricingBasis
                    : null;
            }
            var (status, difference) = Classify(l, customerQuantity, basis == Rebilling.BasisFallbackMargin);
            results.Add(new ReconciliationLineResultDto(l.Id, l.OrganizationId, l.CustomerName, l.ProductName ?? l.ProductId, l.SubscriptionId, l.ChargeType,
                l.ChargeStartDate, l.ChargeEndDate, l.BillableQuantity, customerQuantity, l.Subtotal, revenue, difference, status, basis));
        }
        var counts = new ReconciliationStatusCounts(
            results.Count(r => r.Status == ReconciliationLineStatus.Match), results.Count(r => r.Status == ReconciliationLineStatus.QuantityDiff),
            results.Count(r => r.Status == ReconciliationLineStatus.NoSubscription), results.Count(r => r.Status == ReconciliationLineStatus.NoPrice),
            results.Count(r => r.Status == ReconciliationLineStatus.Adjustment));
        var unresolved = results.Where(r => IsUnresolved(r.Status)).ToList();
        var ordered = results
            .OrderByDescending(r => IsUnresolved(r.Status))
            .ThenByDescending(r => Math.Abs(r.DifferenceUsd))
            .ThenBy(r => r.CustomerName).ThenBy(r => r.Id)
            .ToList();
        return new Computed(ordered, counts, unresolved.Count, unresolved.Sum(r => r.DifferenceUsd));
    }

    /// <summary>The latest ingested invoice (by billing period, then number), the one the console reconciles now.</summary>
    public static async Task<OpenDifferencesDto> OpenDifferencesAsync(AppDbContext db, decimal fallbackMarginPercent, CancellationToken ct)
    {
        // A handful of invoices per month; ordered in memory for provider portability (SQLite cannot order DateTimeOffset).
        var latest = (await db.PartnerInvoices.AsNoTracking().Where(i => i.IngestStatus == InvoiceIngestStatus.Ingested)
                .Select(i => new { i.Id, i.InvoiceNumber, i.BillingPeriodStart, i.IngestedAt }).ToListAsync(ct))
            .OrderByDescending(i => i.BillingPeriodStart ?? i.IngestedAt).ThenByDescending(i => i.InvoiceNumber, StringComparer.Ordinal)
            .FirstOrDefault();
        if (latest is null)
        {
            return new OpenDifferencesDto(null, null, 0, 0m);
        }
        var computed = await ComputeAsync(db, latest.Id, fallbackMarginPercent, ct);
        return new OpenDifferencesDto(latest.Id, latest.InvoiceNumber, computed.UnresolvedLines, computed.UnresolvedDifferenceUsd);
    }
}
