using CspCommerce.Api.Domain;
using CspCommerce.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.Security;

public sealed record MyOrganizationDto(Guid Id, string Name, OrganizationRole Role);

/// <summary>
/// The caller's own access request. <c>OrganizationName</c> is the matched organization, or the company name the user
/// typed when no organization matches yet (<c>OrganizationId</c> null).
/// </summary>
public sealed record MyAccessRequestDto(Guid Id, string OrganizationName, AccessRequestStatus Status, Guid? OrganizationId = null,
    string? RequestedCompanyName = null, string? Message = null);

/// <summary>The "Solicitar acceso" form (Diagnóstico UX-11).</summary>
public sealed record CreateAccessRequest(string? CompanyName, string? Message);

public sealed record MeDto(
    Guid? ObjectId, string? Name, Guid? TenantId, bool IsHomeTenant, bool IsPartnerStaff, IReadOnlyList<string> PartnerRoles,
    IReadOnlyList<MyOrganizationDto> Organizations, MyAccessRequestDto? AccessRequest);

/// <summary>An access request as the partner sees it; <c>OrganizationId</c>/<c>OrganizationName</c> are null when unassigned.</summary>
public sealed record AccessRequestDto(
    Guid Id, Guid? OrganizationId, string? OrganizationName, Guid UserObjectId, Guid TenantId, string? DisplayName,
    string? UserPrincipalName, AccessRequestStatus Status, DateTimeOffset CreatedAt, string? RequestedCompanyName = null,
    string? Message = null);

/// <summary>Approval: the role, and the organization when the request has none yet.</summary>
public sealed record DecideAccessRequest(OrganizationRole Role, Guid? OrganizationId = null);

public static class MeEndpoints
{
    public const string UserPrincipalNameClaim = "preferred_username";

    /// <summary>The caller's identity and memberships, used by the UI to build navigation. Authorization is still enforced per endpoint.</summary>
    public static IEndpointRouteBuilder MapMeEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/me", MeAsync).Produces<MeDto>().WithTags("Identity");
        app.MapPost("/api/v1/me/access-request", RequestAccessAsync)
            .Produces<MyAccessRequestDto>(StatusCodes.Status200OK).Produces<MyAccessRequestDto>(StatusCodes.Status201Created)
            .ProducesValidationProblem().Produces(StatusCodes.Status409Conflict).Produces(StatusCodes.Status429TooManyRequests)
            .RequireRateLimiting(RateLimitPolicies.AccessRequest).WithTags("Identity")
            .WithSummary("Solicitar acceso a una empresa (idempotente por usuario y tenant).");

        var requests = app.MapGroup("/api/v1/access-requests").WithTags("Identity").RequireAuthorization(Policies.ManageOrganizations);
        requests.MapGet("/", ListRequestsAsync).Produces<List<AccessRequestDto>>();
        requests.MapPost("/{id:guid}/approve", ApproveAsync);
        requests.MapPost("/{id:guid}/reject", RejectAsync);
        return app;
    }

    private static async Task<IResult> MeAsync(HttpContext http, ICurrentUser user, AppDbContext db, CancellationToken ct)
    {
        var orgs = await db.OrganizationMemberships.AsNoTracking()
            .Where(m => m.UserObjectId == user.ObjectId)
            .Join(db.Organizations, m => m.OrganizationId, o => o.Id, (m, o) => new { o.Id, o.Name, m.Role })
            .OrderBy(x => x.Name)
            .ToListAsync(ct);
        var roles = Security.PartnerRoles.All.Where(http.User.IsInRole).ToList();
        await RememberEmailAsync(http, user, db, ct);

        // Self-service onboarding: a customer-tenant user with no membership gets a pending request for their own
        // tenant's organization, which the partner approves. Nothing is granted automatically.
        MyAccessRequestDto? request = null;
        if (orgs.Count == 0 && !user.IsPartnerStaff && user is { ObjectId: { } oid, TenantId: { } tid })
        {
            // One request per user and tenant: the automatic one below, or the one the user sent with the form.
            var existing = await db.AccessRequests.FirstOrDefaultAsync(r => r.UserObjectId == oid && r.TenantId == tid, ct);
            var org = user.IsHomeTenant ? null : await OwnTenantOrganizationAsync(db, tid, ct);
            if (existing is null && org is not null)
            {
                existing = NewRequest(http, oid, tid, org.Id);
                db.AccessRequests.Add(existing);
                if (!await TrySaveNewAsync(db, ct))
                {
                    existing = await db.AccessRequests.FirstAsync(r => r.UserObjectId == oid && r.TenantId == tid, ct);
                }
            }
            if (existing is not null)
            {
                request = await ToMyDtoAsync(db, existing, ct);
            }
        }

        return Results.Ok(new MeDto(user.ObjectId, http.User.Identity?.Name, user.TenantId, user.IsHomeTenant, user.IsPartnerStaff, roles,
            orgs.Select(o => new MyOrganizationDto(o.Id, o.Name, o.Role)).ToList(), request));
    }

    /// <summary>
    /// The access request form (Diagnóstico UX-11): any signed-in user without an organization tells the partner which
    /// company they belong to. Idempotent per user and tenant (the unique index backs it under concurrency): sending it
    /// again updates the pending request, and reopens a decided one. Audited like every entity change, rate limited per
    /// user, and announced to the partner through the outbox (<c>AccessRequested</c>). Nothing is granted automatically.
    /// </summary>
    private static async Task<IResult> RequestAccessAsync(CreateAccessRequest body, HttpContext http, ICurrentUser user, AppDbContext db, CancellationToken ct)
    {
        if (user is not { ObjectId: { } oid, TenantId: { } tid })
        {
            // Fail closed without oid/tid (P0-05).
            return Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Tu cuenta no tiene un identificador de usuario y de tenant válidos.");
        }
        if (user.IsPartnerStaff)
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "El equipo del partner no necesita solicitar acceso.");
        }
        var company = CleanLine(body.CompanyName);
        var message = CleanText(body.Message);
        var errors = new Dictionary<string, string[]>();
        if (company is null || company.Length < 2)
        {
            errors["companyName"] = ["Escribe el nombre de tu empresa."];
        }
        else if (company.Length > AccessRequest.CompanyNameMaxLength)
        {
            errors["companyName"] = [$"El nombre de la empresa admite hasta {AccessRequest.CompanyNameMaxLength} caracteres."];
        }
        if (message?.Length > AccessRequest.MessageMaxLength)
        {
            errors["message"] = [$"El mensaje admite hasta {AccessRequest.MessageMaxLength} caracteres."];
        }
        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }
        if (await db.OrganizationMemberships.AnyAsync(m => m.UserObjectId == oid && db.Organizations.Any(o => o.Id == m.OrganizationId), ct))
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Ya tienes acceso a una empresa en este portal.");
        }

        var existing = await db.AccessRequests.FirstOrDefaultAsync(r => r.UserObjectId == oid && r.TenantId == tid, ct);
        var created = false;
        if (existing is null)
        {
            // A customer-tenant user is matched to their own tenant's organization; anyone else waits for the partner.
            var org = user.IsHomeTenant ? null : await OwnTenantOrganizationAsync(db, tid, ct);
            var request = NewRequest(http, oid, tid, org?.Id);
            request.RequestedCompanyName = company;
            request.Message = message;
            db.AccessRequests.Add(request);
            created = await TrySaveNewAsync(db, ct);
            existing = created ? request : await db.AccessRequests.FirstAsync(r => r.UserObjectId == oid && r.TenantId == tid, ct);
        }
        if (!created && (existing.RequestedCompanyName != company || existing.Message != message || existing.Status != AccessRequestStatus.Pending))
        {
            existing.RequestedCompanyName = company;
            existing.Message = message;
            if (existing.Status != AccessRequestStatus.Pending)
            {
                // Rejected (or approved and later removed: the user has no membership now): ask again, matched again to
                // the caller's own tenant's organization only; the partner assigns any other one on approval.
                existing.Status = AccessRequestStatus.Pending;
                existing.DecidedBy = null;
                existing.OrganizationId = user.IsHomeTenant ? null : (await OwnTenantOrganizationAsync(db, tid, ct))?.Id;
            }
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Tu solicitud cambió mientras la enviabas. Vuelve a intentarlo.");
            }
        }
        var dto = await ToMyDtoAsync(db, existing, ct);
        return created ? Results.Created("/api/v1/me", dto) : Results.Ok(dto);
    }

    private static AccessRequest NewRequest(HttpContext http, Guid oid, Guid tid, Guid? organizationId) => new()
    {
        OrganizationId = organizationId,
        UserObjectId = oid,
        TenantId = tid,
        DisplayName = Clip(http.User.Identity?.Name, 200),
        UserPrincipalName = Clip(http.User.FindFirst(UserPrincipalNameClaim)?.Value, 256),
    };

    /// <summary>Saves a new request; false when a concurrent call created the same user+tenant request first.</summary>
    private static async Task<bool> TrySaveNewAsync(AppDbContext db, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }

    /// <summary>
    /// The organization of the caller's own Microsoft tenant. Bypasses the membership filter on purpose (the caller has no
    /// membership yet); RLS still only lets a customer-tenant user read their own tenant's organization.
    /// </summary>
    private static Task<Organization?> OwnTenantOrganizationAsync(AppDbContext db, Guid tenantId, CancellationToken ct) =>
        db.Organizations.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(o => o.PartnerCenterTenantId == tenantId && !o.IsDeleted, ct);

    private static async Task<MyAccessRequestDto> ToMyDtoAsync(AppDbContext db, AccessRequest r, CancellationToken ct)
    {
        var orgName = r.OrganizationId is { } orgId
            ? await db.Organizations.IgnoreQueryFilters().AsNoTracking().Where(o => o.Id == orgId && o.PartnerCenterTenantId == r.TenantId)
                .Select(o => o.Name).FirstOrDefaultAsync(ct)
            : null;
        return new MyAccessRequestDto(r.Id, orgName ?? r.RequestedCompanyName ?? "tu empresa", r.Status, r.OrganizationId, r.RequestedCompanyName, r.Message);
    }

    /// <summary>One line of user text: trimmed, inner whitespace and control characters collapsed to single spaces.</summary>
    internal static string? CleanLine(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }
        var chars = value.Select(c => char.IsControl(c) || char.IsWhiteSpace(c) ? ' ' : c).ToArray();
        return string.Join(' ', new string(chars).Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>Free text: trimmed, line breaks kept (normalized to \n), other control characters removed.</summary>
    internal static string? CleanText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }
        var normalized = value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        return new string(normalized.Where(c => c == '\n' || !char.IsControl(c)).ToArray()).Trim();
    }

    private static async Task<IResult> ListRequestsAsync(AppDbContext db, AccessRequestStatus status = AccessRequestStatus.Pending,
        bool? unassigned = null, CancellationToken ct = default)
    {
        var query = db.AccessRequests.AsNoTracking().Where(r => r.Status == status);
        if (unassigned is { } u)
        {
            query = u ? query.Where(r => r.OrganizationId == null) : query.Where(r => r.OrganizationId != null);
        }
        // Left join: requests without organization are listed too (the partner assigns one when approving).
        var rows = await query
            .GroupJoin(db.Organizations, r => r.OrganizationId, o => o.Id, (r, os) => new { r, os })
            .SelectMany(x => x.os.DefaultIfEmpty(), (x, o) => new { x.r, Name = o == null ? null : o.Name })
            .Take(200).ToListAsync(ct);
        return Results.Ok(rows.OrderBy(x => x.r.CreatedAt).Select(x => new AccessRequestDto(
            x.r.Id, x.r.OrganizationId, x.Name, x.r.UserObjectId, x.r.TenantId, x.r.DisplayName, x.r.UserPrincipalName, x.r.Status, x.r.CreatedAt,
            x.r.RequestedCompanyName, x.r.Message)));
    }

    private static async Task<IResult> ApproveAsync(Guid id, DecideAccessRequest decision, AppDbContext db, ICurrentUser user,
        IOptions<EntraIdOptions> entra, CancellationToken ct)
    {
        var request = await db.AccessRequests.FirstOrDefaultAsync(r => r.Id == id, ct);
        if (request is null)
        {
            return Results.NotFound();
        }
        if (request.Status != AccessRequestStatus.Pending || !Enum.IsDefined(decision.Role))
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Only pending requests can be approved, with a valid role.");
        }
        if (request.OrganizationId is { } assigned && decision.OrganizationId is { } chosen && chosen != assigned)
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "This request already belongs to another organization.");
        }
        var organizationId = request.OrganizationId ?? decision.OrganizationId;
        if (organizationId is null)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["organizationId"] = ["Elige la organización a la que pertenece el usuario."] });
        }
        // The organization must belong to the requester's tenant; a user of the partner's own tenant (e.g. a guest) can
        // join any organization, as the query filters and RLS allow home-tenant members everywhere.
        var homeTenant = string.Equals(request.TenantId.ToString(), entra.Value.TenantId, StringComparison.OrdinalIgnoreCase);
        var org = await db.Organizations.FirstOrDefaultAsync(o => o.Id == organizationId && (homeTenant || o.PartnerCenterTenantId == request.TenantId), ct);
        if (org is null)
        {
            return request.OrganizationId is null && await db.Organizations.AnyAsync(o => o.Id == organizationId, ct)
                ? Results.Problem(statusCode: StatusCodes.Status409Conflict,
                    title: "La organización no corresponde al tenant de Microsoft del usuario: no podría ver sus datos. Vincula primero la organización a ese tenant.")
                : request.OrganizationId is null
                    ? Results.ValidationProblem(new Dictionary<string, string[]> { ["organizationId"] = ["La organización no existe."] })
                    : Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "The organization no longer matches the requester's tenant.");
        }
        request.OrganizationId = org.Id;
        if (!await db.OrganizationMemberships.AnyAsync(m => m.OrganizationId == org.Id && m.UserObjectId == request.UserObjectId, ct))
        {
            db.OrganizationMemberships.Add(new OrganizationMembership
            {
                OrganizationId = org.Id,
                UserObjectId = request.UserObjectId,
                Role = decision.Role,
                Email = NotificationAddress(request.UserPrincipalName),
            });
        }
        request.Status = AccessRequestStatus.Approved;
        request.DecidedBy = user.ObjectId;
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> RejectAsync(Guid id, AppDbContext db, ICurrentUser user, CancellationToken ct)
    {
        var request = await db.AccessRequests.FirstOrDefaultAsync(r => r.Id == id, ct);
        if (request is null)
        {
            return Results.NotFound();
        }
        if (request.Status != AccessRequestStatus.Pending)
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Only pending requests can be rejected.");
        }
        request.Status = AccessRequestStatus.Rejected;
        request.DecidedBy = user.ObjectId;
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    /// <summary>
    /// Keeps each membership's notification address current with the account the user signs in with (Diagnóstico
    /// BE-10). Only memberships of organizations the caller can see, and only when the address changed.
    /// </summary>
    private static async Task RememberEmailAsync(HttpContext http, ICurrentUser user, AppDbContext db, CancellationToken ct)
    {
        var email = NotificationAddress(http.User.FindFirst("email")?.Value) ?? NotificationAddress(http.User.FindFirst(UserPrincipalNameClaim)?.Value);
        if (email is null || user.ObjectId is not { } oid)
        {
            return;
        }
        var stale = await db.OrganizationMemberships
            .Where(m => m.UserObjectId == oid && (m.Email == null || m.Email != email) && db.Organizations.Any(o => o.Id == m.OrganizationId))
            .ToListAsync(ct);
        if (stale.Count == 0)
        {
            return;
        }
        stale.ForEach(m => m.Email = email);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // A concurrent sign-in or an admin edit won; the next sign-in refreshes the address.
            db.ChangeTracker.Clear();
        }
    }

    /// <summary>A plausible mailbox address, or null.</summary>
    internal static string? NotificationAddress(string? value) =>
        value?.Trim() is { Length: > 3 and <= OrganizationMembership.EmailMaxLength } v && v.IndexOf('@') is > 0 and var at && at < v.Length - 1 && !v.Contains(' ')
            ? v : null;

    private static string? Clip(string? value, int max) => value is { Length: var l } && l > max ? value[..max] : value;
}
