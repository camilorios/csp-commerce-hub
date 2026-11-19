using CspCommerce.Api.Domain;
using CspCommerce.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Marketplace;

/// <summary>D1: when "Finalizar plan" takes effect.</summary>
public enum ManagedPlanEndMode
{
    /// <summary>At the end of the current calendar month (UTC): the current period is still charged, the next one is not.</summary>
    EndOfCurrentMonth,

    /// <summary>On the date the partner chooses (end of that day, UTC), from the start of the current month onwards.</summary>
    ChosenDate,
}

/// <summary>D2: what the plans delivered before MANAGED-02 (backfilled as PendingConfirmation) are charged.</summary>
public enum ManagedLegacyPurchases
{
    /// <summary>Nothing until the partner confirms each one (then from the current month, at the percentage frozen by the backfill).</summary>
    PendingConfirmation,

    /// <summary>Charged as if active, at the percentage frozen by the backfill (the catalog's when the migration ran).</summary>
    ChargeFrozenPercent,
}

/// <summary>D3: when a new plan of a service line starts after the previous one was ended.</summary>
public enum ManagedNewPlanStart
{
    /// <summary>From the month after the previous plan's end: one plan per line and period, never two.</summary>
    NextPeriod,

    /// <summary>From its delivery: in the period both overlap, only the new plan is charged.</summary>
    SamePeriod,
}

/// <summary>
/// MANAGED-02: the business decisions about ending and changing managed-services plans, in one place
/// (appsettings <c>ManagedServices:*</c>, see docs/MARKETPLACE.md). The defaults are the decisions the partner confirmed on 2026-11-19.
/// </summary>
public sealed class ManagedServicesOptions
{
    public const string Section = "ManagedServices";

    /// <summary>D1. Default: end of the current month.</summary>
    public ManagedPlanEndMode EndMode { get; set; } = ManagedPlanEndMode.EndOfCurrentMonth;

    /// <summary>D2. Default: backfilled plans are not charged until the partner confirms them.</summary>
    public ManagedLegacyPurchases LegacyPurchases { get; set; } = ManagedLegacyPurchases.PendingConfirmation;

    /// <summary>D3. Default: a new plan starts in the period after the previous one ends.</summary>
    public ManagedNewPlanStart NewPlanStart { get; set; } = ManagedNewPlanStart.NextPeriod;
}

/// <summary>
/// MANAGED-02: the enrollments of managed-services plans (<see cref="ManagedPlanEnrollment"/>): reserving a service line at
/// submission, activating it when provisioning succeeds, ending and confirming it, and which ones a statement charges.
/// </summary>
public static class ManagedPlanEnrollments
{
    /// <summary>The partial unique index: one open enrollment per organization and service line.</summary>
    public const string OpenLineIndexName = "IX_managed_plan_enrollments_OrganizationId_ServiceLine_Open";

    /// <summary>Its filter, portable to SQLite and PostgreSQL.</summary>
    internal const string OpenLineFilter =
        "\"Status\" IN ('Requested', 'PendingConfirmation', 'Active') AND \"EndsAt\" IS NULL AND NOT \"IsDeleted\"";

    /// <summary>The percentage or base of a plan in the cart changed in the catalog before submission: the customer confirms again.</summary>
    public const string PriceChangedCode = "managed-plan-price-changed";

    /// <summary>Orders still in progress: their reservation holds the line. Rejected, cancelled and failed ones do not.</summary>
    internal static readonly OrderStatus[] OpenOrderStatuses =
    [
        OrderStatus.PendingCustomerApproval, OrderStatus.PendingPartnerReview, OrderStatus.Approved, OrderStatus.Provisioning,
    ];

    public static DateTimeOffset StartOfMonth(DateTimeOffset at)
    {
        var utc = at.ToUniversalTime();
        return new DateTimeOffset(utc.Year, utc.Month, 1, 0, 0, 0, TimeSpan.Zero);
    }

    public static DateTimeOffset StartOfNextMonth(DateTimeOffset at) => StartOfMonth(at).AddMonths(1);

    /// <summary>Last second of the month (UTC) of <paramref name="at"/>: the inclusive end of a plan ended that month.</summary>
    public static DateTimeOffset EndOfMonth(DateTimeOffset at) => StartOfNextMonth(at).AddSeconds(-1);

    /// <summary>Last second (UTC) of <paramref name="day"/>.</summary>
    public static DateTimeOffset EndOfDay(DateOnly day) =>
        new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).AddDays(1).AddSeconds(-1);

    /// <summary>A managed-services plan priced as a percentage, whose order line carries the frozen rate.</summary>
    public static bool IsPercentPlan(OrderLine line) =>
        line.Kind == OrderLineKind.NewSubscription && line.ServiceLine is not null && line.PercentOfStatement is not null;

    /// <summary>The save failed because another open enrollment already holds the service line (the race the index resolves).</summary>
    public static bool IsLineTakenViolation(DbUpdateException ex)
    {
        for (Exception? e = ex; e is not null; e = e.InnerException)
        {
            if (e.Message.Contains(OpenLineIndexName, StringComparison.Ordinal) ||
                e.Message.Contains("managed_plan_enrollments.OrganizationId, managed_plan_enrollments.ServiceLine", StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Releases the reservations of <paramref name="line"/> whose order ended without delivering (rejected, cancelled,
    /// provisioning failed, or never submitted), so they no longer hold the index. Tracked changes; the caller saves.
    /// </summary>
    internal static async Task ReleaseStaleReservationsAsync(
        AppDbContext db, Guid organizationId, ManagedServiceLine line, Guid? exceptOrderId, DateTimeOffset now, CancellationToken ct)
    {
        var reserved = await db.ManagedPlanEnrollments
            .Where(e => e.OrganizationId == organizationId && e.ServiceLine == line && e.Status == ManagedPlanEnrollmentStatus.Requested &&
                        e.EndsAt == null && e.SourceOrderId != exceptOrderId)
            .ToListAsync(ct);
        if (reserved.Count == 0)
        {
            return;
        }
        var orderIds = reserved.Select(e => e.SourceOrderId).OfType<Guid>().ToList();
        var orders = await db.Orders.AsNoTracking().Where(o => orderIds.Contains(o.Id))
            .Select(o => new { o.Id, o.Number, o.Status }).ToDictionaryAsync(o => o.Id, ct);
        foreach (var e in reserved)
        {
            var order = e.SourceOrderId is { } id ? orders.GetValueOrDefault(id) : null;
            if (order is not null && OpenOrderStatuses.Contains(order.Status))
            {
                continue;
            }
            e.Status = ManagedPlanEnrollmentStatus.Ended;
            e.EndedAt = now;
            e.EndReason = order is null ? "Reserva liberada: el pedido ya no existe." : $"Reserva liberada: el pedido {order.Number} quedó {order.Status}.";
        }
    }

    /// <summary>
    /// At submission: reserves the service line of each percentage plan of the order (status Requested), in the same save
    /// as the submission. A concurrent submission of the same line fails that save on the unique index.
    /// </summary>
    public static async Task ReserveAsync(AppDbContext db, Order order, IEnumerable<OrderLine> lines, DateTimeOffset now, CancellationToken ct)
    {
        foreach (var line in lines.Where(IsPercentPlan))
        {
            var serviceLine = line.ServiceLine!.Value;
            await ReleaseStaleReservationsAsync(db, order.OrganizationId, serviceLine, order.Id, now, ct);
            var own = await db.ManagedPlanEnrollments.FirstOrDefaultAsync(e => e.SourceOrderLineId == line.Id, ct);
            if (own is null)
            {
                own = new ManagedPlanEnrollment { SourceOrderLineId = line.Id, Origin = ManagedPlanEnrollmentOrigin.Purchase };
                db.ManagedPlanEnrollments.Add(own);
            }
            Snapshot(own, order.OrganizationId, order.Id, line, serviceLine);
            own.Status = ManagedPlanEnrollmentStatus.Requested;
            own.StartsAt = now;
            own.EndsAt = null;
            own.EndedAt = null;
            own.EndedBy = null;
            own.EndReason = null;
        }
    }

    private static void Snapshot(ManagedPlanEnrollment e, Guid organizationId, Guid orderId, OrderLine line, ManagedServiceLine serviceLine)
    {
        e.OrganizationId = organizationId;
        e.SourceOrderId = orderId;
        e.ServiceLine = serviceLine;
        e.CatalogItemId = line.CatalogItemId;
        e.PlanName = line.ItemName ?? "";
        e.Sku = line.Sku;
        e.PercentOfStatement = line.PercentOfStatement!.Value;
        e.PercentBase = line.PercentBase ?? serviceLine;
    }

    /// <summary>
    /// When the live provisioning of a percentage plan succeeds: its enrollment becomes Active with the order line's frozen
    /// rate, starting now or, after a plan of the same line that is still running out its period (D3), in the next one.
    /// Saved at once; returns why it cannot be delivered (another plan holds the line) or null.
    /// </summary>
    public static async Task<string?> ActivateAsync(
        AppDbContext db, Order order, OrderLine line, ManagedServicesOptions options, DateTimeOffset now, CancellationToken ct)
    {
        var serviceLine = line.ServiceLine!.Value;
        await ReleaseStaleReservationsAsync(db, order.OrganizationId, serviceLine, order.Id, now, ct);
        var own = await db.ManagedPlanEnrollments.FirstOrDefaultAsync(e => e.SourceOrderLineId == line.Id, ct);
        var holder = (await db.ManagedPlanEnrollments.AsNoTracking()
                .Where(e => e.OrganizationId == order.OrganizationId && e.ServiceLine == serviceLine && e.EndsAt == null &&
                            e.Status != ManagedPlanEnrollmentStatus.Ended)
                .ToListAsync(ct))
            .FirstOrDefault(e => e.Id != own?.Id && (e.Status != ManagedPlanEnrollmentStatus.Requested || e.SourceOrderId != order.Id));
        if (holder is not null)
        {
            return $"The customer already has (or requested) the {ManagedServicePlans.LineName(serviceLine)} managed-services plan '{holder.PlanName}'; " +
                   "only one plan per service line is allowed.";
        }
        if (own is null)
        {
            // Orders submitted before MANAGED-02 carry no reservation.
            own = new ManagedPlanEnrollment { SourceOrderLineId = line.Id, Origin = ManagedPlanEnrollmentOrigin.Purchase };
            db.ManagedPlanEnrollments.Add(own);
        }
        Snapshot(own, order.OrganizationId, order.Id, line, serviceLine);
        own.Status = ManagedPlanEnrollmentStatus.Active;
        own.StartsAt = await StartForNewPlanAsync(db, order.OrganizationId, serviceLine, own.Id, options, now, ct);
        own.EndsAt = null;
        own.EndedAt = null;
        own.EndedBy = null;
        own.EndReason = null;
        own.ConfirmedAt = now;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsLineTakenViolation(ex))
        {
            DetachPendingEnrollmentChanges(db);
            return $"Another {ManagedServicePlans.LineName(serviceLine)} managed-services plan took the service line at the same time; " +
                   "only one plan per service line is allowed.";
        }
        return null;
    }

    /// <summary>D3: the start of a newly delivered plan, given the plan of the same line that may still be running out its period.</summary>
    internal static async Task<DateTimeOffset> StartForNewPlanAsync(
        AppDbContext db, Guid organizationId, ManagedServiceLine line, Guid exceptId, ManagedServicesOptions options, DateTimeOffset now,
        CancellationToken ct)
    {
        if (options.NewPlanStart == ManagedNewPlanStart.SamePeriod)
        {
            return now;
        }
        // In memory: DateTimeOffset comparisons are not portable to SQLite.
        var ends = await db.ManagedPlanEnrollments.AsNoTracking()
            .Where(e => e.OrganizationId == organizationId && e.ServiceLine == line && e.Id != exceptId &&
                        e.Status == ManagedPlanEnrollmentStatus.Active && e.EndsAt != null)
            .Select(e => e.EndsAt!.Value).ToListAsync(ct);
        var running = ends.Where(e => e >= StartOfMonth(now)).ToList();
        if (running.Count == 0)
        {
            return now;
        }
        var next = StartOfNextMonth(running.Max());
        return next > now ? next : now;
    }

    /// <summary>After a failed save: forget the enrollment changes (and the audit and outbox rows that save added).</summary>
    internal static void DetachPendingEnrollmentChanges(AppDbContext db)
    {
        foreach (var entry in db.ChangeTracker.Entries().ToList())
        {
            if (entry.Entity is ManagedPlanEnrollment || (entry.State == EntityState.Added && entry.Entity is AuditEntry or Notifications.OutboxMessage))
            {
                entry.State = EntityState.Detached;
            }
        }
    }

    /// <summary>
    /// The plans a statement of the period [<paramref name="periodStart"/>, <paramref name="periodEnd"/>] may charge: active
    /// enrollments (and, with D2 = ChargeFrozenPercent, unconfirmed backfilled ones) in force at some point of the period, at
    /// their frozen percentage. <see cref="ManagedServicePlans.BuildStatementLines"/> then charges each one only on the charges
    /// whose own period it covers.
    /// </summary>
    public static async Task<List<ActiveManagedPlan>> ChargedInAsync(
        AppDbContext db, Guid organizationId, DateTimeOffset periodStart, DateTimeOffset periodEnd, ManagedServicesOptions options, CancellationToken ct)
    {
        var chargeBackfill = options.LegacyPurchases == ManagedLegacyPurchases.ChargeFrozenPercent;
        // In memory: DateTimeOffset comparisons are not portable to SQLite.
        var enrollments = await db.ManagedPlanEnrollments.AsNoTracking()
            .Where(e => e.OrganizationId == organizationId &&
                        (e.Status == ManagedPlanEnrollmentStatus.Active || e.Status == ManagedPlanEnrollmentStatus.PendingConfirmation))
            .ToListAsync(ct);
        return enrollments
            .Where(e => e.IsChargedIn(periodStart, periodEnd, chargeBackfill))
            .OrderBy(e => e.ServiceLine).ThenBy(e => e.StartsAt)
            .Select(e => new ActiveManagedPlan(e.CatalogItemId, e.SourceOrderLineId ?? Guid.Empty, e.PlanName, e.ServiceLine, e.PercentOfStatement,
                e.PercentBase, e.StartsAt, e.EndsAt, e.Id))
            .ToList();
    }

    /// <summary>
    /// D2 "Confirmar": the plan becomes Active and is charged from the start of the current month (UTC) at the percentage
    /// frozen by the backfill; earlier periods are never charged retroactively. The caller checks it is pending and saves.
    /// </summary>
    internal static void Confirm(ManagedPlanEnrollment e, Guid? by, DateTimeOffset now)
    {
        e.Status = ManagedPlanEnrollmentStatus.Active;
        e.ConfirmedAt = now;
        e.ConfirmedBy = by;
        var monthStart = StartOfMonth(now);
        if (e.StartsAt < monthStart)
        {
            e.StartsAt = monthStart;
        }
    }

    /// <summary>D1: the inclusive end of a plan the partner ends now, or why the chosen date is not allowed.</summary>
    public static (DateTimeOffset? EndsAt, string? Error) EndFor(
        ManagedPlanEnrollment enrollment, ManagedServicesOptions options, DateOnly? chosen, DateTimeOffset now)
    {
        if (enrollment.Status != ManagedPlanEnrollmentStatus.Active)
        {
            // An unconfirmed or reserved plan was never charged: it ends now.
            return (now, null);
        }
        if (options.EndMode == ManagedPlanEndMode.EndOfCurrentMonth)
        {
            return (EndOfMonth(now), null);
        }
        if (chosen is not { } day)
        {
            return (null, "Choose the date the plan ends.");
        }
        var end = EndOfDay(day);
        if (end < StartOfMonth(now) || end < enrollment.StartsAt)
        {
            return (null, "The end date must be in the current month or later, and not before the plan starts.");
        }
        return (end, null);
    }
}
