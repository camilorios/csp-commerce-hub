using System.Globalization;
using System.Text;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Organizations;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Provisioning;
using CspCommerce.Api.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.PartnerCenter;

/// <summary>
/// SYNC-ONLINE-01: how fresh "Mis suscripciones" is and what the portal should do: show "Actualizado hace X", keep polling
/// while a change is pending, and enable "Actualizar" (and when).
/// </summary>
/// <param name="LastSyncedAt">Latest moment any of the organization's subscriptions was read from Partner Center.</param>
/// <param name="Refreshing">A sync that covers this organization is queued or running.</param>
/// <param name="HasPendingChanges">A change is being applied or confirmed in Partner Center, or a purchase is not listed yet.</param>
/// <param name="RefreshAvailable">"Actualizar" can be used at all (Partner Center enabled and the customer linked).</param>
/// <param name="RefreshAvailableAt">When "Actualizar" can be pressed again (null: now).</param>
/// <param name="SelfServiceDirect">The customer admin's confirmation applies changes in Microsoft right away (self-service direct execution).</param>
/// <param name="SelfServiceCancelMaxQuantity">
/// PROV-AUTO-03: with <paramref name="SelfServiceDirect"/>, cancelling a subscription with at most this many licenses is
/// applied at once; above it the partner approves. 0 when direct cancellations are not available.
/// </param>
public sealed record SubscriptionSyncStatusDto(
    DateTimeOffset? LastSyncedAt, bool Refreshing, bool HasPendingChanges, bool RefreshAvailable, DateTimeOffset? RefreshAvailableAt,
    int ExpectedPropagationMinutes, int PollSeconds, int PollMaxMinutes, bool SelfServiceDirect, int SelfServiceCancelMaxQuantity);

/// <summary>One row of the subscription change log, as the partner's console shows it.</summary>
public sealed record SubscriptionChangeLogDto(
    Guid Id, DateTimeOffset OccurredAt, Guid OrganizationId, string? OrganizationName, Guid? CustomerTenantId,
    Guid? ActorObjectId, string? ActorName, string? ActorUpn, ChangeActorRole ActorRole, ChangeSource Source, ChangeAction Action,
    Guid? SubscriptionId, string? PartnerCenterSubscriptionId, string? ProductName, int? QuantityBefore, int? QuantityAfter,
    string? StatusBefore, string? StatusAfter, ChangeResult Result, string? ResultCode, string? Detail, string? PartnerCenterRequestId,
    Guid? OrderId, string? OrderNumber, string? CorrelationId, string? IpAddress, string? UserAgent);

/// <summary>A row of the change log as a customer sees their own organization's history (no IPs, no partner identities).</summary>
public sealed record CustomerChangeLogDto(
    Guid Id, DateTimeOffset OccurredAt, string? ActorName, ChangeActorRole ActorRole, ChangeSource Source, ChangeAction Action,
    string? ProductName, int? QuantityBefore, int? QuantityAfter, ChangeResult Result, string? ResultCode, Guid? OrderId, string? OrderNumber);

public static class OnlineSyncEndpoints
{
    /// <summary>Codes of the customer's "Actualizar" refusals; the portal shows its own Spanish message for each.</summary>
    public const string RefreshTooSoonCode = "subscription-refresh-too-soon";

    public const string RefreshUnavailableCode = "subscription-refresh-unavailable";

    /// <summary>Most rows a CSV export returns.</summary>
    public const int MaxExportRows = 10_000;

    public static IEndpointRouteBuilder MapOnlineSyncEndpoints(this IEndpointRouteBuilder app)
    {
        var subs = app.MapGroup("/api/v1/organizations/{id:guid}").WithTags("Subscriptions");
        subs.MapPost("/subscriptions/refresh", RefreshAsync).Produces<SyncRunDto>(StatusCodes.Status202Accepted);
        subs.MapGet("/subscriptions/sync-status", StatusAsync).Produces<SubscriptionSyncStatusDto>();
        subs.MapGet("/subscription-changes", CustomerLogAsync).Produces<PagedResult<CustomerChangeLogDto>>();

        app.MapGet("/api/v1/partner-center/sync/schedule", ScheduleAsync).Produces<List<SyncScheduleDto>>().WithTags("Partner Center")
            .RequireAuthorization(Policies.ManageOrganizations);

        // Read-only: the change log has no update or delete endpoint by design (append-only).
        var log = app.MapGroup("/api/v1/subscription-changes").WithTags("Subscription change log")
            .RequireAuthorization(Policies.ManageOrganizations);
        log.MapGet("/", ListAsync).Produces<PagedResult<SubscriptionChangeLogDto>>();
        log.MapGet("/export", ExportAsync).Produces<string>(contentType: "text/csv");
        return app;
    }

    /// <summary>
    /// The customer's "Actualizar": queues a sync of their own organization's subscriptions (read-only). At most one per
    /// organization every CustomerRefreshCooldown (2 minutes by default), across replicas (a unique key per window); 429
    /// with Retry-After otherwise. Organization visibility (query filters and RLS) limits it to the caller's own tenant.
    /// </summary>
    private static async Task<IResult> RefreshAsync(
        Guid id, AppDbContext db, ICurrentUser user, SyncQueue queue, IOptions<PartnerCenterOptions> options, TimeProvider clock,
        Operations.AppInstance instance, HttpContext http, CancellationToken ct)
    {
        var org = await db.Organizations.AsNoTracking().FirstOrDefaultAsync(o => o.Id == id, ct);
        if (org is null)
        {
            return Results.NotFound();
        }
        var o = options.Value;
        if (!o.Enabled || org.PartnerCenterTenantId is not { } tenant ||
            (o.SubscriptionSyncTenantIds is { Length: > 0 } allow && !allow.Any(t => Guid.TryParse(t, out var g) && g == tenant)))
        {
            return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "Subscriptions cannot be refreshed from Partner Center for this organization.",
                extensions: new Dictionary<string, object?> { ["code"] = RefreshUnavailableCode });
        }

        // A sync that already covers this organization answers the request.
        var active = await db.SyncRuns.AsNoTracking()
            .Where(r => r.Kind == SyncKind.Subscriptions && (r.Status == SyncStatus.Pending || r.Status == SyncStatus.Running) &&
                        (r.Scope == SyncRun.AllScope || r.OrganizationId == id))
            .FirstOrDefaultAsync(ct);
        if (active is not null)
        {
            return Results.Accepted(value: PartnerCenterEndpoints.ToDto(active));
        }

        var now = clock.GetUtcNow();
        var cooldown = o.OnlineSync.CustomerRefreshCooldown > TimeSpan.Zero ? o.OnlineSync.CustomerRefreshCooldown : TimeSpan.FromMinutes(2);
        var slot = SyncSchedule.Slot(now, cooldown);
        var run = new SyncRun
        {
            Kind = SyncKind.Subscriptions,
            Status = SyncStatus.Pending,
            Trigger = SyncTrigger.Customer,
            Scope = id.ToString(),
            OrganizationId = id,
            ScheduleKey = $"org:{id:N}@{slot}",
            RequestedBy = user.ObjectId,
            OwnerInstanceId = instance.Id,
        };
        db.SyncRuns.Add(run);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            var retryAfter = SyncSchedule.SlotStart(slot + 1, cooldown) - now;
            var seconds = (int)Math.Ceiling(Math.Max(1, retryAfter.TotalSeconds));
            http.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
            return Results.Problem(statusCode: StatusCodes.Status429TooManyRequests,
                title: "Subscriptions were refreshed moments ago; try again shortly.",
                extensions: new Dictionary<string, object?> { ["code"] = RefreshTooSoonCode, ["retryAfterSeconds"] = seconds });
        }
        await queue.EnqueueAsync(run.Id, ct);
        return Results.Accepted(value: PartnerCenterEndpoints.ToDto(run));
    }

    private static async Task<IResult> StatusAsync(
        Guid id, AppDbContext db, IOptions<PartnerCenterOptions> options, TimeProvider clock, IPartnerCenterWriteAllowlist allowlist, CancellationToken ct)
    {
        var org = await db.Organizations.AsNoTracking().FirstOrDefaultAsync(o => o.Id == id, ct);
        if (org is null)
        {
            return Results.NotFound();
        }
        var o = options.Value;
        var now = clock.GetUtcNow();
        // In memory: DateTimeOffset aggregates are not portable to SQLite.
        var synced = await db.CustomerSubscriptions.AsNoTracking().Where(s => s.OrganizationId == id)
            .Select(s => new { s.LastSyncedAt, s.PendingSourceSince }).ToListAsync(ct);
        var refreshing = await db.SyncRuns.AsNoTracking().AnyAsync(r => r.Kind == SyncKind.Subscriptions &&
            (r.Status == SyncStatus.Pending || r.Status == SyncStatus.Running) && (r.Scope == SyncRun.AllScope || r.OrganizationId == id), ct);
        var pendingOps = await db.ProvisioningOperations.AsNoTracking().AnyAsync(p => p.OrganizationId == id && p.Mode == ProvisioningMode.Live &&
            (p.Status == ProvisioningStatus.Pending || p.Status == ProvisioningStatus.InProgress || p.SourceCheckDueAtMs != null), ct);
        var provisioning = await db.Orders.AsNoTracking().AnyAsync(x => x.OrganizationId == id && x.Status == OrderStatus.Provisioning, ct);

        var cooldown = o.OnlineSync.CustomerRefreshCooldown > TimeSpan.Zero ? o.OnlineSync.CustomerRefreshCooldown : TimeSpan.FromMinutes(2);
        var slot = SyncSchedule.Slot(now, cooldown);
        var usedThisWindow = await db.SyncRuns.AsNoTracking().AnyAsync(r => r.ScheduleKey == $"org:{id:N}@{slot}", ct);
        var available = o.Enabled && org.PartnerCenterTenantId is not null;
        var direct = o.Writes.SelfServiceDirectExecution && await ProvisioningGate.CheckLiveAsync(o, org.PartnerCenterTenantId, allowlist, ct) is null;
        return Results.Ok(new SubscriptionSyncStatusDto(
            synced.Count == 0 ? null : synced.Max(s => s.LastSyncedAt),
            refreshing,
            pendingOps || provisioning || synced.Any(s => s.PendingSourceSince != null),
            available,
            usedThisWindow ? SyncSchedule.SlotStart(slot + 1, cooldown) : null,
            o.OnlineSync.ExpectedPropagationMinutes, o.OnlineSync.PortalPollSeconds, o.OnlineSync.PortalPollMaxMinutes, direct,
            direct ? o.Writes.SelfServiceDirectCancellationMaxQuantity : 0));
    }

    /// <summary>Next automatic run of each sync kind and the latest run of each, for the console.</summary>
    private static async Task<IResult> ScheduleAsync(AppDbContext db, IOptions<PartnerCenterOptions> options, TimeProvider clock, CancellationToken ct)
    {
        var o = options.Value;
        var now = clock.GetUtcNow();
        var result = new List<SyncScheduleDto>();
        foreach (var kind in new[] { SyncKind.Customers, SyncKind.Subscriptions, SyncKind.Products, SyncKind.Catalog })
        {
            var interval = SyncSchedule.Interval(o.OnlineSync, kind);
            var enabled = o.Enabled && interval > TimeSpan.Zero;
            // The latest automatic run: the one of this slot, or of the previous one (keys are unique; no date sorting needed).
            SyncRun? last = null;
            if (interval > TimeSpan.Zero)
            {
                var slot = SyncSchedule.Slot(now, interval);
                string[] keys = [SyncSchedule.Key(kind, slot), SyncSchedule.Key(kind, slot - 1)];
                var runs = await db.SyncRuns.AsNoTracking().Where(r => r.ScheduleKey != null && keys.Contains(r.ScheduleKey)).ToListAsync(ct);
                last = runs.FirstOrDefault(r => r.ScheduleKey == keys[0]) ?? runs.FirstOrDefault();
            }
            result.Add(new SyncScheduleDto(kind, enabled, (int)interval.TotalMinutes,
                enabled ? await SyncSchedule.NextRunAsync(db, o.OnlineSync, kind, now, ct) : null,
                last is null ? null : PartnerCenterEndpoints.ToDto(last)));
        }
        return Results.Ok(result);
    }

    private static IQueryable<SubscriptionChangeLogEntry> Filter(
        IQueryable<SubscriptionChangeLogEntry> query, Guid? organizationId, DateOnly? from, DateOnly? to, ChangeAction? action,
        ChangeSource? source, ChangeResult? result, string? user, string? order = null)
    {
        if (organizationId is { } org)
        {
            query = query.Where(e => e.OrganizationId == org);
        }
        if (from is { } f)
        {
            var ms = new DateTimeOffset(f.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).ToUnixTimeMilliseconds();
            query = query.Where(e => e.OccurredAtMs >= ms);
        }
        if (to is { } t)
        {
            var ms = new DateTimeOffset(t.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).ToUnixTimeMilliseconds();
            query = query.Where(e => e.OccurredAtMs < ms);
        }
        if (action is { } a)
        {
            query = query.Where(e => e.Action == a);
        }
        if (source is { } s)
        {
            query = query.Where(e => e.Source == s);
        }
        if (result is { } r)
        {
            query = query.Where(e => e.Result == r);
        }
        if (!string.IsNullOrWhiteSpace(order))
        {
            // CHANGELOG-APPLIED-01: every step of one order (Solicitado, Enviado a Microsoft, Aplicado…), by number or ID.
            var o = order.Trim();
            query = Guid.TryParse(o, out var orderId)
                ? query.Where(e => e.OrderId == orderId)
                : query.Where(e => e.OrderNumber == o.ToUpperInvariant());
        }
        if (!string.IsNullOrWhiteSpace(user))
        {
            var term = user.Trim();
            query = Guid.TryParse(term, out var oid)
                ? query.Where(e => e.ActorObjectId == oid)
                : query.Where(e => (e.ActorName != null && e.ActorName.ToLower().Contains(term.ToLower())) ||
                                   (e.ActorUpn != null && e.ActorUpn.ToLower().Contains(term.ToLower())));
        }
        return query;
    }

    private static SubscriptionChangeLogDto ToDto(SubscriptionChangeLogEntry e) =>
        new(e.Id, e.OccurredAt, e.OrganizationId, e.OrganizationName, e.CustomerTenantId, e.ActorObjectId, e.ActorName, e.ActorUpn,
            e.ActorRole, e.Source, e.Action, e.SubscriptionId, e.PartnerCenterSubscriptionId, e.ProductName, e.QuantityBefore, e.QuantityAfter,
            e.StatusBefore, e.StatusAfter, e.Result, e.ResultCode, e.Detail, e.PartnerCenterRequestId, e.OrderId, e.OrderNumber,
            e.CorrelationId, e.IpAddress, e.UserAgent);

    /// <summary>The change log across customers, newest first, for platform admins and operators.</summary>
    private static async Task<IResult> ListAsync(
        AppDbContext db, Guid? organizationId = null, DateOnly? from = null, DateOnly? to = null, ChangeAction? action = null,
        ChangeSource? source = null, ChangeResult? result = null, string? user = null, string? order = null, int page = 1, int pageSize = 50,
        CancellationToken ct = default)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, OrganizationEndpoints.MaxPageSize);
        var query = Filter(db.SubscriptionChangeLog.AsNoTracking(), organizationId, from, to, action, source, result, user, order);
        var total = await query.CountAsync(ct);
        var items = await query.OrderByDescending(e => e.OccurredAtMs).ThenByDescending(e => e.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Results.Ok(new PagedResult<SubscriptionChangeLogDto>(items.Select(ToDto).ToList(), page, pageSize, total));
    }

    /// <summary>
    /// CHANGELOG-APPLIED-01: the label of each step, as the console shows it ("Solicitado", "Enviado a Microsoft", "Aplicado",
    /// "No confirmado", "Rechazado", "Error"…), in Spanish or English. The CSV carries it next to the stable code.
    /// </summary>
    public static string ResultLabel(ChangeResult result, bool english = false) => (result, english) switch
    {
        (ChangeResult.Requested, false) => "Solicitado",
        (ChangeResult.Requested, true) => "Requested",
        (ChangeResult.Sent, false) => "Enviado a Microsoft",
        (ChangeResult.Sent, true) => "Sent to Microsoft",
        (ChangeResult.Applied, false) => "Aplicado",
        (ChangeResult.Applied, true) => "Applied",
        (ChangeResult.NotConfirmed, false) => "No confirmado",
        (ChangeResult.NotConfirmed, true) => "Not confirmed",
        (ChangeResult.Rejected, false) => "Rechazado",
        (ChangeResult.Rejected, true) => "Rejected",
        (ChangeResult.Failed, false) => "Error",
        (ChangeResult.Failed, true) => "Error",
        (ChangeResult.Withdrawn, false) => "Retirado",
        (ChangeResult.Withdrawn, true) => "Withdrawn",
        (ChangeResult.Detected, false) => "Detectado en Microsoft",
        (ChangeResult.Detected, true) => "Detected in Microsoft",
        (ChangeResult.Pending, false) => "Pendiente (registro anterior)",
        (ChangeResult.Pending, true) => "Pending (earlier entry)",
        (ChangeResult.Succeeded, false) => "Completado (registro anterior)",
        (ChangeResult.Succeeded, true) => "Completed (earlier entry)",
        _ => result.ToString(),
    };

    /// <summary>
    /// The same rows as a CSV file (UTC times, at most <see cref="MaxExportRows"/>), safe to open in a spreadsheet. The
    /// <c>result</c> column carries the label in <paramref name="lang"/> (es by default; en); the
    /// stable value (e.g. Applied) is in <c>resultValue</c>.
    /// </summary>
    private static async Task<IResult> ExportAsync(
        AppDbContext db, Guid? organizationId = null, DateOnly? from = null, DateOnly? to = null, ChangeAction? action = null,
        ChangeSource? source = null, ChangeResult? result = null, string? user = null, string? order = null, string? lang = null,
        CancellationToken ct = default)
    {
        var english = string.Equals(lang, "en", StringComparison.OrdinalIgnoreCase);
        var rows = await Filter(db.SubscriptionChangeLog.AsNoTracking(), organizationId, from, to, action, source, result, user, order)
            .OrderByDescending(e => e.OccurredAtMs).ThenByDescending(e => e.Id).Take(MaxExportRows).ToListAsync(ct);
        var csv = new StringBuilder();
        csv.AppendLine(string.Join(',', "occurredAtUtc", "organization", "customerTenantId", "userName", "userUpn", "userObjectId", "role",
            "source", "action", "product", "subscriptionId", "partnerCenterSubscriptionId", "quantityBefore", "quantityAfter", "statusBefore",
            "statusAfter", "result", "resultValue", "resultCode", "detail", "partnerCenterRequestId", "orderNumber", "orderId", "correlationId",
            "ipAddress", "userAgent"));
        foreach (var e in rows)
        {
            csv.AppendLine(string.Join(',', new[]
            {
                e.OccurredAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture), e.OrganizationName, e.CustomerTenantId?.ToString(),
                e.ActorName, e.ActorUpn, e.ActorObjectId?.ToString(), e.ActorRole.ToString(), e.Source.ToString(), e.Action.ToString(), e.ProductName,
                e.SubscriptionId?.ToString(), e.PartnerCenterSubscriptionId, e.QuantityBefore?.ToString(CultureInfo.InvariantCulture),
                e.QuantityAfter?.ToString(CultureInfo.InvariantCulture), e.StatusBefore, e.StatusAfter, ResultLabel(e.Result, english), e.Result.ToString(),
                e.ResultCode, e.Detail, e.PartnerCenterRequestId, e.OrderNumber, e.OrderId?.ToString(), e.CorrelationId, e.IpAddress, e.UserAgent,
            }.Select(Csv)));
        }
        return Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv.ToString())).ToArray(), "text/csv; charset=utf-8",
            $"cambios-suscripciones-{DateTime.UtcNow:yyyyMMdd-HHmm}.csv");
    }

    /// <summary>Quotes a CSV field and neutralizes spreadsheet formulas (CSV injection).</summary>
    internal static string Csv(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "";
        }
        if (value[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            value = "'" + value;
        }
        return value.IndexOfAny([',', '"', '\n', '\r', '\'']) >= 0 ? $"\"{value.Replace("\"", "\"\"")}\"" : value;
    }

    /// <summary>The organization's own history for "Mis suscripciones" (members only; query filters and RLS isolate it).</summary>
    private static async Task<IResult> CustomerLogAsync(Guid id, AppDbContext db, int page = 1, int pageSize = 20, CancellationToken ct = default)
    {
        if (!await db.Organizations.AnyAsync(o => o.Id == id, ct))
        {
            return Results.NotFound();
        }
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, OrganizationEndpoints.MaxPageSize);
        // PLAN-TAGS-01: the partner's tag rows are not part of the customer's history.
        var query = db.SubscriptionChangeLog.AsNoTracking()
            .Where(e => e.OrganizationId == id && e.Action != ChangeAction.PlanTagAdded && e.Action != ChangeAction.PlanTagRemoved);
        var total = await query.CountAsync(ct);
        var items = await query.OrderByDescending(e => e.OccurredAtMs).ThenByDescending(e => e.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Results.Ok(new PagedResult<CustomerChangeLogDto>(items.Select(e => new CustomerChangeLogDto(
            e.Id, e.OccurredAt, e.ActorRole == ChangeActorRole.Customer ? e.ActorName : null, e.ActorRole, e.Source, e.Action, e.ProductName,
            e.QuantityBefore, e.QuantityAfter, e.Result, e.ResultCode, e.OrderId, e.OrderNumber)).ToList(), page, pageSize, total));
    }
}
