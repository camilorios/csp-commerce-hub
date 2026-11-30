using CspCommerce.Api.Billing;
using CspCommerce.Api.Domain;
using CspCommerce.Api.PartnerCenter;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.Organizations;

/// <summary>
/// PORTAL-SS-ADMIN-01: state of a customer's self-service portal as the partner's console shows it ("Portal de autoservicio").
/// </summary>
public enum SelfServicePortalState
{
    /// <summary>Active organization where at least one access (membership) was ever registered.</summary>
    Active,

    /// <summary>Active organization where nobody has signed in yet: no membership was ever registered.</summary>
    Unused,

    /// <summary>The organization is suspended: its customer users get no access (403 OrganizationSuspended).</summary>
    Suspended,
}

/// <summary>PORTAL-SS-ADMIN-01: one customer in "Portales de autoservicio" (partner console only).</summary>
/// <param name="ActiveMembers">Memberships that give access right now.</param>
/// <param name="TotalMembers">Every membership ever registered, including those the access rule or a suspension removed.</param>
/// <param name="LastAccessAt">Latest session of any member (the "last session" the access rule refreshes).</param>
public sealed record SelfServicePortalDto(
    Guid OrganizationId, string Name, string CountryCode, Guid? PartnerCenterTenantId, OrganizationStatus Status, SelfServicePortalState State,
    int ActiveMembers, int TotalMembers, DateTimeOffset? LastAccessAt, DateTimeOffset? SuspendedAt, Guid? SuspendedBy, string? SuspensionReason,
    Guid ConcurrencyStamp,
    // LICENSE-INSIGHT-01 (phase 3): the customer's license insight; only in the list and while LicenseInsight:Enabled is on.
    CspCommerce.Api.LicenseInsight.LicenseInsightStatusDto? LicenseInsight = null);

/// <summary>PORTAL-SS-ADMIN-01: indicators over every customer plus one page of customers (filtered by search and state).</summary>
public sealed record SelfServicePortalOverviewDto(
    int Total, int Active, int Unused, int Suspended, DateTimeOffset? LastAccessAt, PagedResult<SelfServicePortalDto> Customers);

public sealed record SuspendPortalRequest(string? Reason, Guid? ConcurrencyStamp = null);

public sealed record ReactivatePortalRequest(Guid? ConcurrencyStamp = null);

public enum RelaunchStepStatus
{
    /// <summary>The step ran (sync queued; draft statements rebuilt).</summary>
    Done,

    /// <summary>A subscription sync covering this customer was already queued or running: it answers the request.</summary>
    AlreadyRunning,

    /// <summary>The step could not run (see the code: Partner Center off, customer not linked, no ingested invoice…).</summary>
    Skipped,

    /// <summary>The caller's role does not allow this step (sync: ManageOrganizations; statements: ManageFinance).</summary>
    NotAllowed,
}

public sealed record RelaunchSyncResult(RelaunchStepStatus Status, string? Code = null, Guid? SyncRunId = null);

/// <param name="LinesAssigned">Lines of the invoice that were ingested before the customer was synced and now belong to it.</param>
public sealed record RelaunchStatementsResult(
    RelaunchStepStatus Status, string? Code = null, Guid? PartnerInvoiceId = null, string? InvoiceNumber = null, int LinesAssigned = 0,
    int Created = 0, int Rebuilt = 0, int SkippedNotDraft = 0);

public sealed record RelaunchPortalResult(Guid OrganizationId, RelaunchSyncResult Sync, RelaunchStatementsResult Statements);

/// <summary>
/// PORTAL-SS-ADMIN-01: the partner's management of customers' self-service portals ("Clientes y acceso" → "Portales de
/// autoservicio"). Suspending blocks the customer's users for real (the access rule answers 403 OrganizationSuspended and
/// the organization's memberships are revoked); no data is deleted and partner roles keep seeing the organization.
/// </summary>
public static class SelfServicePortalEndpoints
{
    public const string AuditSuspended = "PortalSuspended";
    public const string AuditReactivated = "PortalReactivated";
    public const string AuditRelaunched = "PortalRelaunched";

    /// <summary>Reason of the access audit when a reactivation gives back the memberships its suspension had removed.</summary>
    public const string ReactivatedReason = "OrganizationReactivated";

    public const string CodePartnerCenterDisabled = "PartnerCenterDisabled";
    public const string CodeNotLinked = "NotLinked";
    public const string CodeTenantNotAllowed = "TenantNotAllowed";
    public const string CodeNoIngestedInvoice = "NoIngestedInvoice";

    public static IEndpointRouteBuilder MapSelfServicePortalEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/self-service-portals", ListAsync).Produces<SelfServicePortalOverviewDto>().WithTags("Organizations")
            .RequireAuthorization(Policies.PartnerStaff);

        var portal = app.MapGroup("/api/v1/organizations/{id:guid}/portal").WithTags("Organizations");
        // Suspending is the partner's "remove the portal" (no data is deleted): PlatformAdmin, like deleting an organization.
        portal.MapPost("/suspend", SuspendAsync).Produces<SelfServicePortalDto>().RequireAuthorization(Policies.PlatformAdmin);
        portal.MapPost("/reactivate", ReactivateAsync).Produces<SelfServicePortalDto>().RequireAuthorization(Policies.PlatformAdmin);
        // Each step keeps its own existing policy: the sync ManageOrganizations, the draft statements ManageFinance.
        portal.MapPost("/relaunch", RelaunchAsync).Produces<RelaunchPortalResult>().RequireAuthorization(Policies.PartnerStaff);
        return app;
    }

    public static SelfServicePortalState StateOf(OrganizationStatus status, int totalMembers) =>
        status == OrganizationStatus.Suspended ? SelfServicePortalState.Suspended
        : totalMembers > 0 ? SelfServicePortalState.Active
        : SelfServicePortalState.Unused;

    /// <summary>Memberships per organization (removed ones too: they are accesses that were registered).</summary>
    internal sealed record AccessStats(int Active, int Total, DateTimeOffset? LastAccessAt);

    internal static async Task<Dictionary<Guid, AccessStats>> LoadStatsAsync(AppDbContext db, IReadOnlyCollection<Guid>? organizationIds, CancellationToken ct)
    {
        var query = db.OrganizationMemberships.IgnoreQueryFilters().AsNoTracking();
        if (organizationIds is not null)
        {
            query = query.Where(m => organizationIds.Contains(m.OrganizationId));
        }
        // Grouped in memory: SQLite (tests) cannot aggregate DateTimeOffset.
        var rows = await query.Select(m => new { m.OrganizationId, m.IsDeleted, m.LastSignInAt }).ToListAsync(ct);
        return rows.GroupBy(r => r.OrganizationId).ToDictionary(
            g => g.Key,
            g => new AccessStats(g.Count(r => !r.IsDeleted), g.Count(), g.Max(r => r.LastSignInAt)));
    }

    private static SelfServicePortalDto ToDto(Organization o, AccessStats? stats) =>
        new(o.Id, o.Name, o.CountryCode, o.PartnerCenterTenantId, o.Status, StateOf(o.Status, stats?.Total ?? 0), stats?.Active ?? 0,
            stats?.Total ?? 0, stats?.LastAccessAt, o.SuspendedAt, o.SuspendedBy, o.SuspensionReason, o.ConcurrencyStamp);

    private static async Task<IResult> ListAsync(
        AppDbContext db, CspCommerce.Api.LicenseInsight.LicenseInsightStatusReader insight, string? search = null, SelfServicePortalState? state = null, int page = 1, int pageSize = 25, CancellationToken ct = default)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, OrganizationEndpoints.MaxPageSize);

        var organizations = await db.Organizations.AsNoTracking().ToListAsync(ct);
        var stats = await LoadStatsAsync(db, null, ct);
        var all = organizations.Select(o => ToDto(o, stats.GetValueOrDefault(o.Id))).ToList();

        IEnumerable<SelfServicePortalDto> rows = all;
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            // Same search as the organizations list (name, or a pasted tenant or organization ID).
            var matching = Guid.TryParse(term, out var tenantId)
                ? db.Organizations.Where(o => o.PartnerCenterTenantId == tenantId || o.Id == tenantId)
                : db.Organizations.WhereAnyContains(db, term, o => o.Name);
            var ids = (await matching.Select(o => o.Id).ToListAsync(ct)).ToHashSet();
            rows = rows.Where(r => ids.Contains(r.OrganizationId));
        }
        if (state is { } wanted)
        {
            rows = rows.Where(r => r.State == wanted);
        }
        var filtered = rows.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.OrganizationId).ToList();
        var items = filtered.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        // LICENSE-INSIGHT-01 (phase 3): one aggregated query for the page's customers, nothing while the flag is off.
        if (insight.Enabled)
        {
            var states = await insight.LoadAsync(db, items.Select(r => r.OrganizationId).ToList(), ct);
            items = items.Select(r => r with { LicenseInsight = states.GetValueOrDefault(r.OrganizationId) }).ToList();
        }

        return Results.Ok(new SelfServicePortalOverviewDto(
            all.Count,
            all.Count(r => r.State == SelfServicePortalState.Active),
            all.Count(r => r.State == SelfServicePortalState.Unused),
            all.Count(r => r.State == SelfServicePortalState.Suspended),
            all.Max(r => r.LastAccessAt),
            new PagedResult<SelfServicePortalDto>(items, page, pageSize, filtered.Count)));
    }

    private static AuditEntry Audit(AppDbContext db, string action, string entityType, Guid entityId, DateTimeOffset now, string? reason = null) => new()
    {
        OccurredAt = now,
        ActorObjectId = db.Caller.ObjectId,
        Action = action,
        EntityType = entityType,
        EntityId = entityId,
        CorrelationId = db.Caller.CorrelationId,
        Reason = reason,
    };

    private static IResult Conflict(string title, string code) =>
        Results.Problem(statusCode: StatusCodes.Status409Conflict, title: title, extensions: new Dictionary<string, object?> { ["code"] = code });

    private static async Task<IResult> SuspendAsync(
        Guid id, SuspendPortalRequest request, AppDbContext db, CustomerAccessService access, TimeProvider clock, CancellationToken ct)
    {
        var reason = request.Reason?.Trim() ?? "";
        if (reason.Length is < 3 or > Organization.SuspensionReasonMaxLength)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["reason"] = [$"Indica el motivo de la suspensión (entre 3 y {Organization.SuspensionReasonMaxLength} caracteres)."],
            });
        }
        var org = await db.Organizations.FirstOrDefaultAsync(o => o.Id == id, ct);
        if (org is null)
        {
            return Results.NotFound();
        }
        if (request.ConcurrencyStamp is { } stamp)
        {
            db.Entry(org).Property(o => o.ConcurrencyStamp).OriginalValue = stamp;
        }
        if (org.Status == OrganizationStatus.Suspended)
        {
            return Conflict("El portal de autoservicio de este cliente ya está suspendido.", "portal-already-suspended");
        }

        var now = clock.GetUtcNow();
        org.Status = OrganizationStatus.Suspended;
        org.SuspendedAt = now;
        org.SuspendedBy = db.Caller.ObjectId;
        org.SuspensionReason = reason;
        db.AuditEntries.Add(Audit(db, AuditSuspended, nameof(Organization), org.Id, now));

        // Every current membership is removed (soft delete, like the access rule does): the tenant filters and Row-Level
        // Security then keep every customer user out, including members assigned by hand, on every replica.
        var reasonCode = nameof(CustomerAccessReason.OrganizationSuspended);
        foreach (var membership in await db.OrganizationMemberships.Where(m => m.OrganizationId == id).ToListAsync(ct))
        {
            membership.RevokedReason = reasonCode;
            db.OrganizationMemberships.Remove(membership);
            db.AuditEntries.Add(Audit(db, CustomerAccessService.AuditRevoked, nameof(OrganizationMembership), membership.Id, now, reasonCode));
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict("El cliente fue modificado por otra persona. Recarga y vuelve a intentarlo.", "concurrency");
        }
        access.InvalidateDecisions();
        return Results.Ok(ToDto(org, (await LoadStatsAsync(db, [id], ct)).GetValueOrDefault(id)));
    }

    private static async Task<IResult> ReactivateAsync(
        Guid id, ReactivatePortalRequest? request, AppDbContext db, CustomerAccessService access, TimeProvider clock, CancellationToken ct)
    {
        var org = await db.Organizations.FirstOrDefaultAsync(o => o.Id == id, ct);
        if (org is null)
        {
            return Results.NotFound();
        }
        if (request?.ConcurrencyStamp is { } stamp)
        {
            db.Entry(org).Property(o => o.ConcurrencyStamp).OriginalValue = stamp;
        }
        if (org.Status != OrganizationStatus.Suspended)
        {
            return Conflict("El portal de autoservicio de este cliente no está suspendido.", "portal-not-suspended");
        }

        var now = clock.GetUtcNow();
        org.Status = OrganizationStatus.Active;
        org.SuspendedAt = null;
        org.SuspendedBy = null;
        org.SuspensionReason = null;
        db.AuditEntries.Add(Audit(db, AuditReactivated, nameof(Organization), org.Id, now));

        // The memberships the suspension removed come back (the same rows). The access rule evaluates each user again on
        // their next request, so a customer user who is no longer Global Administrator loses it again at once.
        var suspendedReason = nameof(CustomerAccessReason.OrganizationSuspended);
        var removed = await db.OrganizationMemberships.IgnoreQueryFilters()
            .Where(m => m.OrganizationId == id && m.IsDeleted && m.RevokedReason == suspendedReason)
            .ToListAsync(ct);
        foreach (var membership in removed)
        {
            membership.IsDeleted = false;
            membership.DeletedAt = null;
            membership.DeletedBy = null;
            membership.RevokedReason = null;
            db.AuditEntries.Add(Audit(db, CustomerAccessService.AuditGranted, nameof(OrganizationMembership), membership.Id, now, ReactivatedReason));
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict("El cliente fue modificado por otra persona. Recarga y vuelve a intentarlo.", "concurrency");
        }
        access.InvalidateDecisions();
        return Results.Ok(ToDto(org, (await LoadStatsAsync(db, [id], ct)).GetValueOrDefault(id)));
    }

    /// <summary>
    /// "Relanzar": re-reads the customer's subscriptions from Partner Center (the existing per-organization sync run, queued
    /// for the sync worker) and rebuilds its draft statements from the latest ingested invoice, assigning first the lines
    /// that were ingested before the customer was synced. Nothing is approved, issued or emailed.
    /// </summary>
    private static async Task<IResult> RelaunchAsync(
        Guid id, AppDbContext db, HttpContext http, IAuthorizationService authorization, SyncQueue queue, BillingService billing,
        IOptions<PartnerCenterOptions> partnerCenter, Operations.AppInstance instance, TimeProvider clock, CancellationToken ct)
    {
        var org = await db.Organizations.AsNoTracking().FirstOrDefaultAsync(o => o.Id == id, ct);
        if (org is null)
        {
            return Results.NotFound();
        }

        var canSync = (await authorization.AuthorizeAsync(http.User, Policies.ManageOrganizations)).Succeeded;
        var canBill = (await authorization.AuthorizeAsync(http.User, Policies.ManageFinance)).Succeeded;
        var sync = canSync ? await QueueSyncAsync(org, db, queue, partnerCenter.Value, instance, ct) : new RelaunchSyncResult(RelaunchStepStatus.NotAllowed);
        var statements = canBill ? await RebuildStatementsAsync(org, db, billing, ct) : new RelaunchStatementsResult(RelaunchStepStatus.NotAllowed);

        db.AuditEntries.Add(Audit(db, AuditRelaunched, nameof(Organization), org.Id, clock.GetUtcNow()));
        await db.SaveChangesAsync(ct);
        return Results.Ok(new RelaunchPortalResult(org.Id, sync, statements));
    }

    private static async Task<RelaunchSyncResult> QueueSyncAsync(
        Organization org, AppDbContext db, SyncQueue queue, PartnerCenterOptions options, Operations.AppInstance instance, CancellationToken ct)
    {
        if (!options.Enabled)
        {
            return new RelaunchSyncResult(RelaunchStepStatus.Skipped, CodePartnerCenterDisabled);
        }
        if (org.PartnerCenterTenantId is not { } tenant)
        {
            return new RelaunchSyncResult(RelaunchStepStatus.Skipped, CodeNotLinked);
        }
        // Same allow-list as the customer's own "Actualizar".
        if (options.SubscriptionSyncTenantIds is { Length: > 0 } allow && !allow.Any(t => Guid.TryParse(t, out var g) && g == tenant))
        {
            return new RelaunchSyncResult(RelaunchStepStatus.Skipped, CodeTenantNotAllowed);
        }

        var active = await db.SyncRuns.AsNoTracking()
            .Where(r => r.Kind == SyncKind.Subscriptions && (r.Status == SyncStatus.Pending || r.Status == SyncStatus.Running) &&
                        (r.Scope == SyncRun.AllScope || r.OrganizationId == org.Id))
            .FirstOrDefaultAsync(ct);
        if (active is not null)
        {
            return new RelaunchSyncResult(RelaunchStepStatus.AlreadyRunning, SyncRunId: active.Id);
        }

        // The existing per-organization run (as the customer's "Actualizar" and the first sign-in use), requested by staff.
        var run = new SyncRun
        {
            Kind = SyncKind.Subscriptions,
            Status = SyncStatus.Pending,
            Trigger = SyncTrigger.Manual,
            Scope = org.Id.ToString(),
            OrganizationId = org.Id,
            RequestedBy = db.Caller.ObjectId,
            OwnerInstanceId = instance.Id,
        };
        db.SyncRuns.Add(run);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Another request queued it a moment ago (one active run per kind and scope).
            db.Entry(run).State = EntityState.Detached;
            return new RelaunchSyncResult(RelaunchStepStatus.AlreadyRunning);
        }
        await queue.EnqueueAsync(run.Id, ct);
        return new RelaunchSyncResult(RelaunchStepStatus.Done, SyncRunId: run.Id);
    }

    private static async Task<RelaunchStatementsResult> RebuildStatementsAsync(Organization org, AppDbContext db, BillingService billing, CancellationToken ct)
    {
        // Sorted in memory: SQLite (tests) cannot order by DateTimeOffset.
        var invoices = await db.PartnerInvoices.AsNoTracking()
            .Where(i => i.IngestStatus == InvoiceIngestStatus.Ingested)
            .Select(i => new { i.Id, i.InvoiceNumber, i.IngestedAt, i.CreatedAt })
            .ToListAsync(ct);
        var latest = invoices.OrderByDescending(i => i.IngestedAt ?? i.CreatedAt).ThenByDescending(i => i.CreatedAt).FirstOrDefault();
        if (latest is null)
        {
            return new RelaunchStatementsResult(RelaunchStepStatus.Skipped, CodeNoIngestedInvoice);
        }

        var assigned = 0;
        if (org.PartnerCenterTenantId is { } tenant)
        {
            // Lines ingested before this customer was an organization were left unassigned (not billed): they are its own.
            var orphans = await db.ReconciliationLines
                .Where(l => l.PartnerInvoiceId == latest.Id && l.OrganizationId == null && l.CustomerTenantId == tenant)
                .ToListAsync(ct);
            foreach (var line in orphans)
            {
                line.OrganizationId = org.Id;
            }
            assigned = orphans.Count;
            if (assigned > 0)
            {
                await db.SaveChangesAsync(ct);
            }
        }

        var result = await billing.GenerateDraftStatementsAsync(db, latest.Id, ct, org.Id);
        return new RelaunchStatementsResult(RelaunchStepStatus.Done, null, latest.Id, latest.InvoiceNumber, assigned, result.Created, result.Rebuilt,
            result.SkippedNotDraft);
    }
}
