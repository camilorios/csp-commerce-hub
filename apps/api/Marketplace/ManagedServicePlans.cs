using System.Globalization;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Marketplace;

/// <summary>
/// A managed-services plan a statement may charge (MANAGED-02: from its enrollment, at the percentage and base frozen when
/// it was bought, never the catalog's current values), charged on the base charges whose period overlaps
/// [<paramref name="Since"/>, <paramref name="Until"/>].
/// </summary>
public sealed record ActiveManagedPlan(
    Guid CatalogItemId, Guid OrderLineId, string Name, ManagedServiceLine ServiceLine, decimal Percent, ManagedServiceLine PercentBase,
    DateTimeOffset Since, DateTimeOffset? Until = null, Guid? EnrollmentId = null)
{
    /// <summary>The plan was in force during a charge of [start, end] (a charge without dates counts).</summary>
    public bool Covers(DateTimeOffset? chargeStart, DateTimeOffset? chargeEnd)
    {
        var start = chargeStart ?? chargeEnd;
        var end = chargeEnd ?? chargeStart;
        return (end is null || Since <= end) && (Until is null || start is null || Until >= start);
    }
}

/// <summary>
/// MANAGED-01: managed-services plans (Business, Enterprise, VIP) priced as a percentage of the customer's monthly statement
/// of account, independent per service line (Microsoft 365 or Microsoft Azure).
/// <list type="bullet">
/// <item>MANAGED-02: what a customer holds is its enrollment (<see cref="ManagedPlanEnrollments"/>): reserved at submission,
/// active once its order line was delivered live (not a dry run), with the percentage and base frozen on the order line, and
/// charged until the partner ends it.</item>
/// <item>At most one open plan per service line and customer, enforced by a unique index. To change plan the partner ends the
/// current one; then the line is free.</item>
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
    /// Plans the organization holds at <paramref name="asOf"/>, one per service line: MANAGED-02 enrollments delivered
    /// (active, or backfilled and pending confirmation) whose period [StartsAt, EndsAt] includes <paramref name="asOf"/>,
    /// the most recent when two overlap. The rate is the one frozen in the enrollment.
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
        var enrollments = await db.ManagedPlanEnrollments.AsNoTracking()
            .Where(e => (organizationId == null || e.OrganizationId == organizationId) &&
                        (e.Status == ManagedPlanEnrollmentStatus.Active || e.Status == ManagedPlanEnrollmentStatus.PendingConfirmation))
            .ToListAsync(ct);
        // In memory: DateTimeOffset comparisons are not portable to SQLite.
        return enrollments
            .Where(e => e.StartsAt <= asOf && (e.EndsAt is null || e.EndsAt >= asOf))
            .GroupBy(e => e.OrganizationId)
            .ToDictionary(
                g => g.Key,
                g => g.GroupBy(e => e.ServiceLine)
                    .Select(l => l.OrderByDescending(e => e.StartsAt).First())
                    .OrderBy(e => e.ServiceLine)
                    .Select(e => new ActiveManagedPlan(e.CatalogItemId, e.SourceOrderLineId ?? Guid.Empty, e.PlanName, e.ServiceLine,
                        e.PercentOfStatement, e.PercentBase, e.StartsAt, e.EndsAt, e.Id))
                    .ToList());
    }

    /// <summary>
    /// Why the organization cannot add a plan of <paramref name="line"/> to <paramref name="orderId"/>: it already holds one
    /// (active, pending confirmation, or reserved by another order in progress), or another line of this order requests one.
    /// Null when it may. Rejected, cancelled and failed orders, and ended plans, no longer hold the line. Advisory: the unique
    /// index of the enrollments decides a race at submission.
    /// </summary>
    public static async Task<string?> LineConflictAsync(
        AppDbContext db, Guid organizationId, Guid orderId, Guid? exceptLineId, ManagedServiceLine line, CancellationToken ct)
    {
        var name = LineName(line);
        var held = await db.ManagedPlanEnrollments.AsNoTracking()
            .Where(e => e.OrganizationId == organizationId && e.ServiceLine == line && e.EndsAt == null &&
                        (e.Status == ManagedPlanEnrollmentStatus.Active || e.Status == ManagedPlanEnrollmentStatus.PendingConfirmation))
            .ToListAsync(ct);
        if (held.FirstOrDefault(e => e.SourceOrderLineId is null || e.SourceOrderLineId != exceptLineId) is { } active)
        {
            return $"The organization already has the {name} managed-services plan '{active.PlanName}'. Only one plan per service line is allowed; " +
                   "to change plan, ask your provider to end the current one first.";
        }
        var requested = await (
            from l in db.OrderLines.AsNoTracking()
            join o in db.Orders.AsNoTracking() on l.OrderId equals o.Id
            join item in db.CatalogItems.AsNoTracking() on l.CatalogItemId equals item.Id
            where o.OrganizationId == organizationId && l.Kind == OrderLineKind.NewSubscription && item.Kind == CatalogItemKind.ManagedService &&
                  (l.PercentOfStatement != null || item.PricingModel == CatalogPricingModel.PercentOfStatement) &&
                  (o.Id == orderId || ManagedPlanEnrollments.OpenOrderStatuses.Contains(o.Status))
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
    /// Statement lines for the organization's plans: one per plan whose base subtotal (charges of the base's category,
    /// before taxes) is positive. MANAGED-02: a charge counts for a plan only when its period overlaps the plan's (so an
    /// ended plan stops at its end and a new one starts at its start); when two plans of the same service line overlap a
    /// charge, only the one that started last takes it. They are charges, so a rebuild of the draft recalculates them.
    /// </summary>
    public static List<StatementLine> BuildStatementLines(IReadOnlyList<ActiveManagedPlan> plans, IReadOnlyCollection<StatementLine> charges, string currency)
    {
        var bases = AttributeBases(plans, charges);
        var result = new List<StatementLine>();
        for (var i = 0; i < plans.Count; i++)
        {
            var plan = plans[i];
            var baseLines = bases[i];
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

    /// <summary>
    /// The charges each plan is calculated on (same order as <paramref name="plans"/>): for every charge (not deleted) and
    /// every service line, at most one plan of that line takes it, the one that started last among those whose base
    /// category matches and whose period covers the charge. Shared by <see cref="BuildStatementLines"/> and its tests.
    /// </summary>
    internal static List<StatementLine>[] AttributeBases(IReadOnlyList<ActiveManagedPlan> plans, IReadOnlyCollection<StatementLine> charges)
    {
        var bases = plans.Select(_ => new List<StatementLine>()).ToArray();
        foreach (var charge in charges.Where(l => l.Kind == StatementLineKind.Charge && !l.IsDeleted))
        {
            foreach (var sameLine in Enumerable.Range(0, plans.Count).GroupBy(i => plans[i].ServiceLine))
            {
                var owner = sameLine
                    .Where(i => BaseCategory(plans[i].PercentBase) == charge.Category && plans[i].Covers(charge.ChargeStartDate, charge.ChargeEndDate))
                    .OrderByDescending(i => plans[i].Since).Select(i => (int?)i).FirstOrDefault();
                if (owner is { } index)
                {
                    bases[index].Add(charge);
                }
            }
        }
        return bases;
    }
}
