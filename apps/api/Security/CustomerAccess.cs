using System.Security.Claims;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Gdap;
using CspCommerce.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.Security;

/// <summary>ACCESS-AUTO-01: options of the automatic access of customer administrators (<c>CustomerAccess</c>).</summary>
public sealed class CustomerAccessOptions
{
    public const string Section = "CustomerAccess";

    /// <summary>
    /// Also require an active GDAP relationship with the customer (GDAP-01 read, table <c>gdap_relationships</c>). Off by
    /// default. Only applies while <c>Gdap:Enabled</c> is on: with the read off nobody would have a verified relationship,
    /// so the option is ignored and a warning is logged at startup instead of locking every customer out.
    /// </summary>
    public bool RequireActiveGdap { get; set; }

    /// <summary>How long one decision is reused for the same user and token claims, so a page does not re-check on every call.</summary>
    public int DecisionCacheSeconds { get; set; } = 60;

    /// <summary>The member's "last session" is refreshed at most this often.</summary>
    public int LastSignInRefreshMinutes { get; set; } = 15;

    /// <summary>
    /// ACCESS-AUTO-03: a customer tenant that is not an organization yet is looked up live in Partner Center
    /// (<c>GET /v1/customers/{tid}</c>) while it signs in, and its organization is created when Partner Center knows it.
    /// On by default; only applies while <c>PartnerCenter:Enabled</c> is on (otherwise only synced customers get in).
    /// </summary>
    public bool LiveTenantLookup { get; set; } = true;

    /// <summary>ACCESS-AUTO-03: how long a lookup's answer (customer or not) is reused. Failures are never cached.</summary>
    public int LiveTenantLookupCacheSeconds { get; set; } = 300;

    /// <summary>ACCESS-AUTO-03: how long a sign-in waits for Partner Center before rejecting it (<c>PartnerCenterUnavailable</c>).</summary>
    public int LiveTenantLookupTimeoutSeconds { get; set; } = 10;
}

/// <summary>Outcome of the access rule for a user of a customer tenant.</summary>
public enum CustomerAccessReason
{
    /// <summary>Global Administrator of an active customer organization: enters as CustomerAdmin.</summary>
    Granted,

    /// <summary>The token has <c>wids</c> but not the Global Administrator role (not assigned, or not activated in PIM).</summary>
    NotGlobalAdmin,

    /// <summary>The token has no <c>wids</c> claim at all: the API app registration does not emit it. Fails closed.</summary>
    WidsMissing,

    /// <summary>The tenant is not an organization synced from Partner Center (or the token has no tenant).</summary>
    TenantNotCustomer,

    /// <summary>The organization exists but is suspended.</summary>
    OrganizationSuspended,

    /// <summary><c>CustomerAccess:RequireActiveGdap</c> is on and the customer has no active (verified) GDAP relationship.</summary>
    GdapInactive,
}

/// <summary>What <c>/me</c> tells a user of a customer tenant about their access; null for the partner's own tenant.</summary>
public sealed record CustomerAccessDto(bool Granted, CustomerAccessReason Reason, string Message);

/// <summary>
/// ACCESS-AUTO-01: who may enter the portal of an organization, decided from the token on every session (no manual
/// assignment, no access requests). A user of a customer tenant gets in when (1) their tenant (<c>tid</c>) is an
/// organization synced from Partner Center and Active, and (2) their token carries the Entra role Global Administrator in
/// <c>wids</c> (template <see cref="GlobalAdministratorRoleTemplateId"/>; with PIM it must be activated before signing in);
/// optionally (3) the customer has an active GDAP relationship (<see cref="CustomerAccessOptions.RequireActiveGdap"/>).
/// Same rule as camilorios/portal-soporte (ControlAcceso.cs). The partner's own tenant is never evaluated.
/// </summary>
public static class CustomerAccessRule
{
    /// <summary>Template ID of the Entra role Global Administrator, as it appears in the <c>wids</c> claim.</summary>
    public const string GlobalAdministratorRoleTemplateId = "62e90394-69f5-4237-9190-012177145e10";

    public const string WidsClaim = "wids";

    public static bool HasWids(ClaimsPrincipal principal) => principal.FindFirst(WidsClaim) is not null;

    public static bool IsGlobalAdmin(ClaimsPrincipal principal) =>
        principal.FindAll(WidsClaim).Any(c => string.Equals(c.Value.Trim(), GlobalAdministratorRoleTemplateId, StringComparison.OrdinalIgnoreCase));

    /// <summary>The rule itself, in order: customer tenant, organization active, wids present, Global Administrator, GDAP.</summary>
    public static CustomerAccessReason Evaluate(Organization? organization, bool hasWids, bool isGlobalAdmin, bool requireGdap, bool gdapActive) =>
        organization is null ? CustomerAccessReason.TenantNotCustomer
        : organization.Status != OrganizationStatus.Active ? CustomerAccessReason.OrganizationSuspended
        : !hasWids ? CustomerAccessReason.WidsMissing
        : !isGlobalAdmin ? CustomerAccessReason.NotGlobalAdmin
        : requireGdap && !gdapActive ? CustomerAccessReason.GdapInactive
        : CustomerAccessReason.Granted;

    /// <summary>The message the portal shows (Spanish; the portal translates by <see cref="CustomerAccessReason"/>).</summary>
    public static string Message(CustomerAccessReason reason) => reason switch
    {
        CustomerAccessReason.Granted => "Acceso concedido como administrador de tu organización.",
        CustomerAccessReason.NotGlobalAdmin =>
            "Solo los Administradores globales de tu organización pueden entrar. Si usas PIM, activa el rol antes de iniciar sesión.",
        CustomerAccessReason.WidsMissing =>
            "No pudimos comprobar tus roles de Microsoft Entra: tu sesión no incluye los roles de directorio. Avisa a tu proveedor.",
        CustomerAccessReason.TenantNotCustomer => "Tu organización de Microsoft no es cliente de este portal.",
        CustomerAccessReason.OrganizationSuspended => "El acceso de tu organización a este portal está suspendido. Contacta a tu partner.",
        CustomerAccessReason.GdapInactive =>
            "Tu organización no tiene una relación de administración delegada (GDAP) activa con tu proveedor. Contáctalo para renovarla.",
        _ => "No tienes acceso a este portal.",
    };
}

/// <summary>
/// Acts for the access rule: exempt from RLS like background work (the user has no membership yet, and RLS would refuse
/// the one the rule creates), but audited with the user's own object ID.
/// </summary>
internal sealed class CustomerAccessActor(Guid objectId, Guid tenantId, string? correlationId) : ICurrentUser
{
    public Guid? ObjectId { get; } = objectId;
    public bool IsPartnerStaff => true;
    public Guid? TenantId { get; } = tenantId;
    public bool IsHomeTenant => false;
    public bool IsSystem => true;
    public string? CorrelationId { get; } = correlationId;
}

/// <summary>Applies <see cref="CustomerAccessRule"/>: creates, keeps or removes the caller's automatic membership.</summary>
public sealed class CustomerAccessService(
    IServiceScopeFactory scopes, IOptions<CustomerAccessOptions> options, IOptions<GdapOptions> gdapOptions, TimeProvider clock,
    IMemoryCache cache, ILogger<CustomerAccessService> logger)
{
    public const string AuditGranted = "AccessGranted";
    public const string AuditRevoked = "AccessRevoked";

    // PORTAL-SS-ADMIN-01: part of every cached decision's key; bumping it makes every user be evaluated again at once.
    private long _generation;

    /// <summary>
    /// PORTAL-SS-ADMIN-01: forgets this instance's cached decisions, e.g. right after the partner suspends or reactivates a
    /// portal, so the change applies on the very next request instead of after <see cref="CustomerAccessOptions.DecisionCacheSeconds"/>.
    /// Other replicas keep theirs for at most that long, but the suspension also revokes the memberships, so their data is
    /// already out of reach through the tenant filters and Row-Level Security.
    /// </summary>
    public void InvalidateDecisions() => Interlocked.Increment(ref _generation);

    /// <summary>RequireActiveGdap only counts while the GDAP read is on (documented; warned at startup otherwise).</summary>
    public bool GdapRequired => options.Value.RequireActiveGdap && gdapOptions.Value.Enabled;

    /// <summary>Evaluates the rule for the current caller and brings their membership in line with it. Null for the partner's tenant.</summary>
    public async Task<CustomerAccessDto?> EnsureAsync(ClaimsPrincipal principal, ICurrentUser user, CancellationToken ct)
    {
        if (user.IsHomeTenant || principal.Identity?.IsAuthenticated != true)
        {
            return null;
        }
        if (user is not { ObjectId: { } oid, TenantId: { } tid })
        {
            // Fail closed without oid/tid (P0-05).
            return Dto(CustomerAccessReason.TenantNotCustomer);
        }
        var hasWids = CustomerAccessRule.HasWids(principal);
        var isGlobalAdmin = CustomerAccessRule.IsGlobalAdmin(principal);
        var key = $"customer-access:{Interlocked.Read(ref _generation)}:{oid}:{tid}:{hasWids}:{isGlobalAdmin}";
        if (cache.TryGetValue(key, out CustomerAccessReason cached))
        {
            return Dto(cached);
        }

        var reason = await ApplyAsync(principal, oid, tid, hasWids, isGlobalAdmin, user.CorrelationId, ct);
        var seconds = options.Value.DecisionCacheSeconds;
        if (seconds > 0)
        {
            cache.Set(key, reason, TimeSpan.FromSeconds(seconds));
        }
        return Dto(reason);
    }

    private static CustomerAccessDto Dto(CustomerAccessReason reason) =>
        new(reason == CustomerAccessReason.Granted, reason, CustomerAccessRule.Message(reason));

    private async Task<CustomerAccessReason> ApplyAsync(ClaimsPrincipal principal, Guid oid, Guid tid, bool hasWids, bool isGlobalAdmin,
        string? correlationId, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var dbOptions = scope.ServiceProvider.GetRequiredService<DbContextOptions<AppDbContext>>();
        await using var db = new AppDbContext(dbOptions, new CustomerAccessActor(oid, tid, correlationId), clock);

        var org = await db.Organizations.FirstOrDefaultAsync(o => o.PartnerCenterTenantId == tid, ct);
        var gdapActive = false;
        if (org is not null && GdapRequired)
        {
            var reader = scope.ServiceProvider.GetRequiredService<GdapStatusReader>();
            // Unverified (stale or never read) counts as inactive: fail closed.
            gdapActive = (await reader.LoadAsync(db, tid, ct)).For(tid).IsActive;
        }
        var reason = CustomerAccessRule.Evaluate(org, hasWids, isGlobalAdmin, GdapRequired, gdapActive);
        logger.LogInformation("Customer access for tenant {TenantId}: wids={HasWids} globalAdmin={GlobalAdmin} -> {Reason}", tid, hasWids, isGlobalAdmin, reason);
        if (org is null)
        {
            return reason;
        }

        try
        {
            await SyncMembershipAsync(db, principal, org, oid, tid, reason, hasWids ? isGlobalAdmin : null, ct);
        }
        catch (DbUpdateException ex)
        {
            // A concurrent first request of the same user did it first (unique membership per organization and user),
            // or an admin edit won; the decision stands and the next session evaluates again.
            logger.LogInformation(ex, "Customer access membership update for tenant {TenantId} lost a race; keeping the decision", tid);
        }
        return reason;
    }

    private async Task SyncMembershipAsync(AppDbContext db, ClaimsPrincipal principal, Organization org, Guid oid, Guid tid,
        CustomerAccessReason reason, bool? isGlobalAdmin, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var membership = await db.OrganizationMemberships.IgnoreQueryFilters()
            .FirstOrDefaultAsync(m => m.OrganizationId == org.Id && m.UserObjectId == oid, ct);
        var email = MeEndpoints.NotificationAddress(principal.FindFirst("email")?.Value)
            ?? MeEndpoints.NotificationAddress(principal.FindFirst(MeEndpoints.UserPrincipalNameClaim)?.Value);
        string? audit = null;

        if (reason == CustomerAccessReason.Granted)
        {
            if (membership is null)
            {
                membership = new OrganizationMembership { OrganizationId = org.Id, UserObjectId = oid };
                db.OrganizationMemberships.Add(membership);
                audit = AuditGranted;
            }
            else if (membership.IsDeleted)
            {
                // Back in (e.g. PIM activated again): the same row returns, so its history stays in one place.
                membership.IsDeleted = false;
                membership.DeletedAt = null;
                membership.DeletedBy = null;
                audit = AuditGranted;
            }
            if (audit is not null)
            {
                membership.Origin = MembershipOrigin.AutoGlobalAdmin;
                membership.RevokedReason = null;
            }
            membership.Role = OrganizationRole.CustomerAdmin;
            membership.IsGlobalAdmin = true;
            if (email is not null)
            {
                membership.Email = email;
            }
            if (audit is not null || membership.LastSignInAt is null
                || now - membership.LastSignInAt >= TimeSpan.FromMinutes(options.Value.LastSignInRefreshMinutes))
            {
                membership.LastSignInAt = now;
            }
        }
        else if (membership is { IsDeleted: false })
        {
            // No longer meets the rule (not Global Administrator, PIM not active, organization suspended, no GDAP):
            // the membership, automatic or assigned by hand before ACCESS-AUTO-01, is removed (soft delete).
            membership.IsGlobalAdmin = isGlobalAdmin;
            membership.RevokedReason = reason.ToString();
            membership.LastSignInAt = now;
            db.OrganizationMemberships.Remove(membership);
            audit = AuditRevoked;
        }
        else
        {
            return;
        }

        if (audit is not null)
        {
            db.AuditEntries.Add(new AuditEntry
            {
                OccurredAt = now,
                ActorObjectId = oid,
                Action = audit,
                EntityType = nameof(OrganizationMembership),
                EntityId = membership.Id,
                CorrelationId = db.Caller.CorrelationId,
                TenantId = tid,
                Reason = reason.ToString(),
            });
        }
        if (db.ChangeTracker.HasChanges())
        {
            await db.SaveChangesAsync(ct);
        }
        if (audit is not null)
        {
            logger.LogInformation("Customer access {Action} for tenant {TenantId} in organization {OrganizationId}: {Reason}", audit, tid, org.Id, reason);
        }
    }
}

/// <summary>
/// Runs the rule on every authenticated request of a customer-tenant user (decisions are cached briefly). A denied user
/// only reaches <c>GET /api/v1/me</c>, which explains why; everything else answers 403 with the reason.
/// </summary>
public sealed class CustomerAccessMiddleware(RequestDelegate next)
{
    public const string ItemKey = "cspch.customer-access";
    public const string MePath = "/api/v1/me";

    public async Task InvokeAsync(HttpContext context, ICurrentUser user, CustomerAccessService access)
    {
        if (context.User.Identity?.IsAuthenticated == true && !user.IsHomeTenant)
        {
            var decision = await access.EnsureAsync(context.User, user, context.RequestAborted);
            context.Items[ItemKey] = decision;
            if (decision is { Granted: false } && context.Request.Path.StartsWithSegments("/api")
                && !(HttpMethods.IsGet(context.Request.Method) && context.Request.Path.Equals(MePath, StringComparison.OrdinalIgnoreCase)))
            {
                await Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: decision.Message,
                    extensions: new Dictionary<string, object?> { ["code"] = decision.Reason.ToString() }).ExecuteAsync(context);
                return;
            }
        }
        await next(context);
    }
}
