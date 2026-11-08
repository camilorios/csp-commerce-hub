using CspCommerce.Api.Domain;
using CspCommerce.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Security;

public sealed record MyOrganizationDto(Guid Id, string Name, OrganizationRole Role);

/// <summary>Pending self-service access request of a customer-tenant user without a membership.</summary>
public sealed record MyAccessRequestDto(Guid Id, string OrganizationName, AccessRequestStatus Status);

public sealed record MeDto(
    Guid? ObjectId, string? Name, Guid? TenantId, bool IsHomeTenant, bool IsPartnerStaff, IReadOnlyList<string> PartnerRoles,
    IReadOnlyList<MyOrganizationDto> Organizations, MyAccessRequestDto? AccessRequest);

public sealed record AccessRequestDto(
    Guid Id, Guid OrganizationId, string OrganizationName, Guid UserObjectId, Guid TenantId, string? DisplayName,
    string? UserPrincipalName, AccessRequestStatus Status, DateTimeOffset CreatedAt);

public sealed record DecideAccessRequest(OrganizationRole Role);

public static class MeEndpoints
{
    public const string UserPrincipalNameClaim = "preferred_username";

    /// <summary>The caller's identity and memberships, used by the UI to build navigation. Authorization is still enforced per endpoint.</summary>
    public static IEndpointRouteBuilder MapMeEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/me", MeAsync).Produces<MeDto>().WithTags("Identity");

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
        if (!user.IsHomeTenant && orgs.Count == 0 && user is { ObjectId: { } oid, TenantId: { } tid })
        {
            var org = await db.Organizations.IgnoreQueryFilters().AsNoTracking()
                .FirstOrDefaultAsync(o => o.PartnerCenterTenantId == tid && !o.IsDeleted, ct);
            if (org is not null)
            {
                var existing = await db.AccessRequests.FirstOrDefaultAsync(r => r.UserObjectId == oid && r.OrganizationId == org.Id, ct);
                if (existing is null)
                {
                    existing = new AccessRequest
                    {
                        OrganizationId = org.Id,
                        UserObjectId = oid,
                        TenantId = tid,
                        DisplayName = Clip(http.User.Identity?.Name, 200),
                        UserPrincipalName = Clip(http.User.FindFirst(UserPrincipalNameClaim)?.Value, 256),
                    };
                    db.AccessRequests.Add(existing);
                    await db.SaveChangesAsync(ct);
                }
                request = new MyAccessRequestDto(existing.Id, org.Name, existing.Status);
            }
        }

        return Results.Ok(new MeDto(user.ObjectId, http.User.Identity?.Name, user.TenantId, user.IsHomeTenant, user.IsPartnerStaff, roles,
            orgs.Select(o => new MyOrganizationDto(o.Id, o.Name, o.Role)).ToList(), request));
    }

    private static async Task<IResult> ListRequestsAsync(AppDbContext db, AccessRequestStatus status = AccessRequestStatus.Pending, CancellationToken ct = default)
    {
        var rows = await db.AccessRequests.AsNoTracking().Where(r => r.Status == status)
            .Join(db.Organizations, r => r.OrganizationId, o => o.Id, (r, o) => new { r, o.Name })
            .Take(200).ToListAsync(ct);
        return Results.Ok(rows.OrderBy(x => x.r.CreatedAt).Select(x => new AccessRequestDto(
            x.r.Id, x.r.OrganizationId, x.Name, x.r.UserObjectId, x.r.TenantId, x.r.DisplayName, x.r.UserPrincipalName, x.r.Status, x.r.CreatedAt)));
    }

    private static async Task<IResult> ApproveAsync(Guid id, DecideAccessRequest decision, AppDbContext db, ICurrentUser user, CancellationToken ct)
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
        // The organization must still belong to the requester's tenant.
        var org = await db.Organizations.FirstOrDefaultAsync(o => o.Id == request.OrganizationId && o.PartnerCenterTenantId == request.TenantId, ct);
        if (org is null)
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "The organization no longer matches the requester's tenant.");
        }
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
