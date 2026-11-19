using System.Globalization;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Marketplace;

/// <summary>A managed-services plan a customer holds: bought through the portal and delivered (live, not a simulation).</summary>
public sealed record ActiveManagedPlan(
    Guid CatalogItemId, Guid OrderLineId, string Name, ManagedServiceLine ServiceLine, decimal Percent, ManagedServiceLine PercentBase,
    DateTimeOffset Since);

/// <summary>
/// MANAGED-01: managed-services plans (Business, Enterprise, VIP) priced as a percentage of the customer's monthly statement
/// of account, independent per service line (Microsoft 365 or Microsoft Azure).
/// <list type="bullet">
/// <item>A plan is active once its order line was delivered live (provisioning operation succeeded, not a dry run). The
/// percentage and base are the ones snapshotted on the order line; lines bought before MANAGED-01 use the catalog's.</item>
/// <item>At most one active (or requested) plan per service line and customer. Changing plan within a line has no flow yet,
/// so it is refused with a clear code until the partner ends the current plan.</item>
/// <item>The fee is <c>percent × subtotal of the base</c> of the statement, rounded to 2 decimals in the statement's
/// currency. Statement revenue is already before taxes. A base of zero or less (only credits) adds no line.</item>
/// </list>
/// </summary>
public static class ManagedServicePlans
{
    /// <summary>One of the standard plans of the managed-services template (console) and of the MANAGED-01 migration.</summary>
    public sealed record PlanTemplate(
        string Sku, string Name, ManagedServiceLine ServiceLine, decimal Percent, string BestFor, string? Badge, string[] Highlights);

    /// <summary>
    /// The standard plans: Business 10 %, Enterprise 15 % and VIP 25 %, for Microsoft 365 (administration of the licensing
    /// tenant) and for Microsoft Azure (cloud services). Highlights are editable sample text.
    /// </summary>
    public static readonly PlanTemplate[] Templates =
    [
        new("MS-M365-BUSINESS", "Business", ManagedServiceLine.Microsoft365, 10m, "Administración esencial de tu tenant de Microsoft 365", null,
            ["Altas, bajas y cambios de licencias", "Gestión de usuarios, grupos y buzones", "Soporte 8x5 por portal y correo", "Reporte mensual de licenciamiento"]),
        new("MS-M365-ENTERPRISE", "Enterprise", ManagedServiceLine.Microsoft365, 15m, "Tenant con más usuarios, seguridad y cumplimiento", "Popular",
            ["Todo lo de Business", "Soporte 24/7 (N1/N2)", "Políticas de seguridad y cumplimiento del tenant", "Optimización de licencias y costos", "Revisiones trimestrales"]),
        new("MS-M365-VIP", "VIP", ManagedServiceLine.Microsoft365, 25m, "Atención dedicada y prioritaria para tu tenant", null,
            ["Todo lo de Enterprise", "Gerente de cuenta dedicado", "Soporte prioritario 24/7 (N1/N2/N3)", "Gobierno avanzado: Entra ID, Intune y Defender", "SLA y reportes a la medida"]),
        new("MS-AZURE-BUSINESS", "Business", ManagedServiceLine.Azure, 10m, "Operación esencial de tus servicios de Azure", null,
            ["Monitoreo de recursos y alertas", "Gestión de suscripciones y accesos (RBAC)", "Soporte 8x5 por portal y correo", "Reporte mensual de consumo"]),
        new("MS-AZURE-ENTERPRISE", "Enterprise", ManagedServiceLine.Azure, 15m, "Cargas productivas con respaldo y optimización de costos", "Popular",
            ["Todo lo de Business", "Soporte 24/7 (N1/N2)", "Respaldo y recuperación", "Optimización de costos (FinOps)", "Revisiones trimestrales de arquitectura"]),
        new("MS-AZURE-VIP", "VIP", ManagedServiceLine.Azure, 25m, "Atención dedicada para tus cargas críticas en Azure", null,
            ["Todo lo de Enterprise", "Arquitecto de nube dedicado", "Soporte prioritario 24/7 (N1/N2/N3)", "Seguridad y cumplimiento (Defender for Cloud)", "SLA y reportes a la medida"]),
    ];

    /// <summary>
    /// MANAGED-01 renames of the first template's plans, by SKU (their stable key; the row ID never changes), in the order
    /// they are applied. The old Enterprise moves to VIP first so its name is free before the old Professional becomes
    /// Enterprise; new SKUs carry the service line, so none of them can collide with an old one.
    /// </summary>
    public static readonly (string OldSku, string NewSku)[] LegacyRenames =
    [
        ("MS-ENTERPRISE", "MS-M365-VIP"),
        ("MS-PROFESSIONAL", "MS-M365-ENTERPRISE"),
        ("MS-ESSENTIAL", "MS-M365-BUSINESS"),
    ];

    public const string BasisManagedPercent = "managed-percent";

    /// <summary>The customer already has (or requested) a Microsoft 365 managed-services plan.</summary>
    public const string LineTakenMicrosoft365Code = "managed-plan-line-taken-microsoft365";

    /// <summary>The customer already has (or requested) an Azure managed-services plan.</summary>
    public const string LineTakenAzureCode = "managed-plan-line-taken-azure";

    public static string LineTakenCode(ManagedServiceLine line) =>
        line == ManagedServiceLine.Azure ? LineTakenAzureCode : LineTakenMicrosoft365Code;

    public static string LineName(ManagedServiceLine line) => line == ManagedServiceLine.Azure ? "Microsoft Azure" : "Microsoft 365";

    /// <summary>Statement charges a percentage base is calculated on: Azure → Azure charges; Microsoft 365 → license charges (not Azure).</summary>
    public static StatementLineCategory BaseCategory(ManagedServiceLine percentBase) =>
        percentBase == ManagedServiceLine.Azure ? StatementLineCategory.AzureConsumption : StatementLineCategory.License;

    /// <summary>percent × base, rounded half away from zero to 2 decimals; 0 when the base is zero or negative.</summary>
    public static decimal Fee(decimal percent, decimal baseAmount) =>
        baseAmount <= 0 || percent <= 0 ? 0m : decimal.Round(baseAmount * percent / 100m, 2, MidpointRounding.AwayFromZero);

    public static string PercentText(decimal percent) => percent.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>
    /// Plans of the organization delivered on or before <paramref name="asOf"/>, one per service line (the most recent
    /// when legacy data holds more than one).
    /// </summary>
    public static async Task<List<ActiveManagedPlan>> ActiveAsync(AppDbContext db, Guid organizationId, DateTimeOffset asOf, CancellationToken ct) =>
        (await ActiveByOrganizationAsync(db, organizationId, asOf, ct)).GetValueOrDefault(organizationId) ?? [];

    /// <summary>
    /// ADMIN-SUP-01: <see cref="ActiveAsync"/> for every organization the caller sees (or only <paramref name="organizationId"/>),
    /// in one query.
    /// </summary>
    public static async Task<Dictionary<Guid, List<ActiveManagedPlan>>> ActiveByOrganizationAsync(
        AppDbContext db, Guid? organizationId, DateTimeOffset asOf, CancellationToken ct)
    {
        var delivered = await (
            from op in db.ProvisioningOperations.AsNoTracking()
            where (organizationId == null || op.OrganizationId == organizationId) && op.Mode == ProvisioningMode.Live &&
                  op.Status == ProvisioningStatus.Succeeded && op.Kind == OrderLineKind.NewSubscription
            join line in db.OrderLines.AsNoTracking() on op.OrderLineId equals line.Id
            select new { op.OrganizationId, op.CompletedAt, op.CreatedAt, Line = line }).ToListAsync(ct);
        // The line's snapshot is the contract; the catalog item fills in lines bought before MANAGED-01. A soft-deleted item is
        // not loaded, so only lines with their own snapshot keep counting then.
        var itemIds = delivered.Select(d => d.Line.CatalogItemId).Distinct().ToList();
        var items = await db.CatalogItems.AsNoTracking().Where(i => itemIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
        var rows = delivered
            .Select(d => new { d.OrganizationId, d.CompletedAt, d.CreatedAt, d.Line, Item = items.GetValueOrDefault(d.Line.CatalogItemId) })
            .Where(r => r.Line.ServiceLine is not null || r.Item?.Kind == CatalogItemKind.ManagedService)
            .ToList();

        return rows
            .Select(r =>
            {
                var serviceLine = r.Line.ServiceLine ?? r.Item?.ServiceLine;
                var percent = r.Line.PercentOfStatement ?? (r.Item is { IsPercentPriced: true } ? r.Item.PercentOfStatement : null);
                var percentBase = r.Line.PercentBase ?? r.Item?.EffectivePercentBase;
                var since = r.CompletedAt ?? r.CreatedAt;
                return serviceLine is { } sl && percent is { } p && percentBase is { } b && since <= asOf
                    ? (r.OrganizationId, Plan: new ActiveManagedPlan(r.Line.CatalogItemId, r.Line.Id, r.Line.ItemName ?? r.Item?.Name ?? "", sl, p, b, since))
                    : ((Guid OrganizationId, ActiveManagedPlan Plan)?)null;
            })
            .OfType<(Guid OrganizationId, ActiveManagedPlan Plan)>()
            .GroupBy(x => x.OrganizationId)
            .ToDictionary(
                g => g.Key,
                g => g.Select(x => x.Plan)
                    .GroupBy(p => p.ServiceLine)
                    .Select(l => l.OrderByDescending(p => p.Since).First())
                    .OrderBy(p => p.ServiceLine)
                    .ToList());
    }

    private static readonly OrderStatus[] OpenStatuses =
    [
        OrderStatus.PendingCustomerApproval, OrderStatus.PendingPartnerReview, OrderStatus.Approved, OrderStatus.Provisioning,
        OrderStatus.ProvisioningFailed,
    ];

    /// <summary>
    /// Why the organization cannot add a plan of <paramref name="line"/> to <paramref name="orderId"/>: it already holds one
    /// (active), another line of this order requests one, or another submitted order still in progress does. Null when it may.
    /// </summary>
    public static async Task<string?> LineConflictAsync(
        AppDbContext db, Guid organizationId, Guid orderId, Guid? exceptLineId, ManagedServiceLine line, CancellationToken ct)
    {
        var name = LineName(line);
        if ((await ActiveAsync(db, organizationId, DateTimeOffset.MaxValue, ct)).FirstOrDefault(p => p.ServiceLine == line) is { } active &&
            active.OrderLineId != exceptLineId)
        {
            return $"The organization already has the {name} managed-services plan '{active.Name}'. Only one plan per service line is allowed; " +
                   "to change plan, ask your provider to end the current one first.";
        }
        var requested = await (
            from l in db.OrderLines.AsNoTracking()
            join o in db.Orders.AsNoTracking() on l.OrderId equals o.Id
            join item in db.CatalogItems.AsNoTracking() on l.CatalogItemId equals item.Id
            where o.OrganizationId == organizationId && l.Kind == OrderLineKind.NewSubscription && item.Kind == CatalogItemKind.ManagedService &&
                  (o.Id == orderId || OpenStatuses.Contains(o.Status))
            select new { l.Id, l.OrderId, l.ServiceLine, ItemLine = item.ServiceLine, o.Number }).ToListAsync(ct);
        var other = requested.FirstOrDefault(r => r.Id != exceptLineId && (r.ServiceLine ?? r.ItemLine) == line);
        if (other is null)
        {
            return null;
        }
        return other.OrderId == orderId
            ? $"This order already includes a {name} managed-services plan. Only one plan per service line is allowed."
            : $"Order {other.Number} already requests a {name} managed-services plan. Only one plan per service line is allowed.";
    }

    /// <summary>
    /// Statement lines for the organization's active plans: one per plan whose base subtotal (charges of the base's category,
    /// before taxes) is positive. They are charges, so a rebuild of the draft recalculates them.
    /// </summary>
    public static List<StatementLine> BuildStatementLines(IReadOnlyList<ActiveManagedPlan> plans, IReadOnlyCollection<StatementLine> charges, string currency)
    {
        var result = new List<StatementLine>();
        foreach (var plan in plans)
        {
            var category = BaseCategory(plan.PercentBase);
            var baseLines = charges.Where(l => l.Kind == StatementLineKind.Charge && !l.IsDeleted && l.Category == category).ToList();
            var baseAmount = baseLines.Sum(l => l.RevenueUsd);
            var fee = Fee(plan.Percent, baseAmount);
            if (fee <= 0)
            {
                continue;
            }
            result.Add(new StatementLine
            {
                Kind = StatementLineKind.Charge,
                Category = StatementLineCategory.ManagedService,
                Description = $"Servicios administrados {LineName(plan.ServiceLine)} · Plan {plan.Name} · {PercentText(plan.Percent)}% de " +
                              $"{baseAmount.ToString("N2", CultureInfo.InvariantCulture)} {currency} de {LineName(plan.PercentBase)}",
                Quantity = 1,
                CostUsd = 0,
                RevenueUsd = fee,
                ChargeStartDate = baseLines.Min(l => l.ChargeStartDate),
                ChargeEndDate = baseLines.Max(l => l.ChargeEndDate),
                PricingBasis = BasisManagedPercent,
            });
        }
        return result;
    }
}
