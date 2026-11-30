using CspCommerce.Api.Domain;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Organizations;

public sealed record OrganizationDto(
    Guid Id,
    string Name,
    string CountryCode,
    Guid? PartnerCenterTenantId,
    OrganizationStatus Status,
    Guid ConcurrencyStamp,
    DateTimeOffset CreatedAt,
    // GDAP-01: only for partner staff and while Gdap:Enabled is on; null otherwise.
    CspCommerce.Api.Gdap.GdapStatusDto? Gdap = null,
    // PORTAL-SS-ADMIN-01: state of the customer's self-service portal; only for partner staff, null otherwise.
    SelfServicePortalState? Portal = null,
    // LICENSE-INSIGHT-01 (phase 3): the customer's license insight; only for partner staff while LicenseInsight:Enabled is on.
    CspCommerce.Api.LicenseInsight.LicenseInsightStatusDto? LicenseInsight = null);

public sealed record CreateOrganizationRequest(string? Name, string? CountryCode, Guid? PartnerCenterTenantId);

public sealed record UpdateOrganizationRequest(string? Name, string? CountryCode, OrganizationStatus? Status, Guid ConcurrencyStamp);

public sealed record AddMemberRequest(Guid UserObjectId, OrganizationRole Role);

/// <summary>
/// A member as the partner's console shows it (read only since ACCESS-AUTO-01): how they got in, their last session, whether
/// their last token still had Global Administrator, and, for members the rule removed, when and why.
/// </summary>
public sealed record MemberDto(
    Guid Id, Guid UserObjectId, OrganizationRole Role, string? Email = null, MembershipOrigin Origin = MembershipOrigin.Manual,
    DateTimeOffset? LastSignInAt = null, bool? IsGlobalAdmin = null, bool Active = true, string? RevokedReason = null,
    DateTimeOffset? RevokedAt = null);

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount);

public static class OrganizationEndpoints
{
    public const int MaxPageSize = 100;

    public static IEndpointRouteBuilder MapOrganizationEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/organizations").WithTags("Organizations");

        group.MapGet("/", ListAsync).Produces<PagedResult<OrganizationDto>>();
        group.MapGet("/{id:guid}", GetAsync).Produces<OrganizationDto>().WithName("GetOrganization");
        group.MapPost("/", CreateAsync).Produces<OrganizationDto>().RequireAuthorization(Policies.ManageOrganizations);
        group.MapPut("/{id:guid}", UpdateAsync).Produces<OrganizationDto>().RequireAuthorization(Policies.ManageOrganizations);
        group.MapDelete("/{id:guid}", DeleteAsync).RequireAuthorization(Policies.PlatformAdmin);
        // ACCESS-AUTO-01: the console no longer assigns members (customers get in automatically). The endpoint stays for
        // the partner's own accounts (e.g. staff opening a customer's view); a manual membership of a customer-tenant user
        // is re-evaluated by the automatic rule on their next request.
        group.MapPost("/{id:guid}/members", AddMemberAsync).Produces<MemberDto>().RequireAuthorization(Policies.ManageOrganizations);
        group.MapGet("/{id:guid}/members", ListMembersAsync).Produces<List<MemberDto>>().RequireAuthorization(Policies.ManageOrganizations);

        return app;
    }

    private static OrganizationDto ToDto(Organization o) =>
        new(o.Id, o.Name, o.CountryCode, o.PartnerCenterTenantId, o.Status, o.ConcurrencyStamp, o.CreatedAt);

    private static async Task<IResult> ListAsync(
        AppDbContext db, ICurrentUser user, CspCommerce.Api.Gdap.GdapStatusReader gdapReader,
        CspCommerce.Api.LicenseInsight.LicenseInsightStatusReader insight, string? search = null, GdapState? gdap = null,
        int page = 1, int pageSize = 50, SelfServicePortalState? portal = null, CancellationToken ct = default)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);

        var query = db.Organizations.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLower();
            // Also matches a pasted Partner Center tenant ID.
            query = Guid.TryParse(term, out var tenantId)
                ? query.Where(o => o.PartnerCenterTenantId == tenantId || o.Id == tenantId)
                : query.WhereAnyContains(db, search, o => o.Name);
        }
        // GDAP-01: partner staff see each customer's GDAP state and can filter by it.
        var snapshot = user.IsPartnerStaff && gdapReader.Enabled ? await gdapReader.LoadAsync(db, null, ct) : null;
        if (snapshot is not null && gdap is { } state)
        {
            var candidates = await query.Select(o => new { o.Id, o.PartnerCenterTenantId }).ToListAsync(ct);
            var ids = candidates.Where(o => snapshot.For(o.PartnerCenterTenantId).State == state).Select(o => o.Id).ToList();
            query = query.Where(o => ids.Contains(o.Id));
        }
        // PORTAL-SS-ADMIN-01: partner staff can filter by the self-service portal's state (memberships ever registered).
        if (user.IsPartnerStaff && portal is { } wanted)
        {
            var candidates = await query.Select(o => new { o.Id, o.Status }).ToListAsync(ct);
            var stats = await SelfServicePortalEndpoints.LoadStatsAsync(db, null, ct);
            var ids = candidates
                .Where(o => SelfServicePortalEndpoints.StateOf(o.Status, stats.GetValueOrDefault(o.Id)?.Total ?? 0) == wanted)
                .Select(o => o.Id).ToList();
            query = query.Where(o => ids.Contains(o.Id));
        }
        var total = await query.CountAsync(ct);
        var items = await query
            .OrderBy(o => o.Name).ThenBy(o => o.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync(ct);

        var pageStats = user.IsPartnerStaff ? await SelfServicePortalEndpoints.LoadStatsAsync(db, items.Select(o => o.Id).ToList(), ct) : null;
        var insightStates = user.IsPartnerStaff && insight.Enabled ? await insight.LoadAsync(db, items.Select(o => o.Id).ToList(), ct) : null;
        var dtos = items.Select(o =>
        {
            var dto = snapshot is null ? ToDto(o) : ToDto(o) with { Gdap = CspCommerce.Api.Gdap.GdapEndpoints.ToDto(snapshot, o.PartnerCenterTenantId) };
            dto = pageStats is null ? dto : dto with { Portal = SelfServicePortalEndpoints.StateOf(o.Status, pageStats.GetValueOrDefault(o.Id)?.Total ?? 0) };
            return insightStates is null ? dto : dto with { LicenseInsight = insightStates.GetValueOrDefault(o.Id) };
        }).ToList();
        return Results.Ok(new PagedResult<OrganizationDto>(dtos, page, pageSize, total));
    }

    private static async Task<IResult> GetAsync(Guid id, AppDbContext db, CancellationToken ct)
    {
        // The tenant query filter makes other customers' organizations indistinguishable from missing ones.
        var org = await db.Organizations.AsNoTracking().FirstOrDefaultAsync(o => o.Id == id, ct);
        return org is null ? Results.NotFound() : Results.Ok(ToDto(org));
    }

    private static async Task<IResult> CreateAsync(CreateOrganizationRequest request, AppDbContext db, CancellationToken ct)
    {
        var errors = OrganizationValidation.Validate(request.Name, request.CountryCode, requireAll: true);
        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        if (request.PartnerCenterTenantId is { } tenantId &&
            await db.Organizations.IgnoreQueryFilters().AnyAsync(o => o.PartnerCenterTenantId == tenantId, ct))
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Partner Center tenant already linked to an organization.");
        }

        var org = new Organization
        {
            Name = request.Name!.Trim(),
            CountryCode = request.CountryCode!.Trim().ToUpperInvariant(),
            PartnerCenterTenantId = request.PartnerCenterTenantId,
        };
        db.Organizations.Add(org);
        await db.SaveChangesAsync(ct);

        return Results.CreatedAtRoute("GetOrganization", new { id = org.Id }, ToDto(org));
    }

    private static async Task<IResult> UpdateAsync(Guid id, UpdateOrganizationRequest request, AppDbContext db, CancellationToken ct)
    {
        var errors = OrganizationValidation.Validate(request.Name, request.CountryCode, requireAll: false);
        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var org = await db.Organizations.FirstOrDefaultAsync(o => o.Id == id, ct);
        if (org is null)
        {
            return Results.NotFound();
        }

        // Compare against the stamp the client last read, not the one just loaded.
        db.Entry(org).Property(o => o.ConcurrencyStamp).OriginalValue = request.ConcurrencyStamp;
        if (request.Name is not null)
        {
            org.Name = request.Name.Trim();
        }
        if (request.CountryCode is not null)
        {
            org.CountryCode = request.CountryCode.Trim().ToUpperInvariant();
        }
        if (request.Status is { } status)
        {
            org.Status = status;
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "The organization was modified by someone else. Reload and retry.");
        }

        return Results.Ok(ToDto(org));
    }

    private static async Task<IResult> DeleteAsync(Guid id, AppDbContext db, CancellationToken ct)
    {
        var org = await db.Organizations.FirstOrDefaultAsync(o => o.Id == id, ct);
        if (org is null)
        {
            return Results.NotFound();
        }

        db.Organizations.Remove(org); // converted to a soft delete by AppDbContext
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> ListMembersAsync(Guid id, AppDbContext db, CancellationToken ct)
    {
        if (!await db.Organizations.AnyAsync(o => o.Id == id, ct))
        {
            return Results.NotFound();
        }
        // Partner staff only (ManageOrganizations): members the automatic rule removed are listed too, so the console
        // shows who lost access and why. Explicit organization, and RLS still applies.
        var rows = await db.OrganizationMemberships.IgnoreQueryFilters().AsNoTracking()
            .Where(m => m.OrganizationId == id)
            .ToListAsync(ct);
        var members = rows
            .OrderBy(m => m.IsDeleted).ThenBy(m => m.Role).ThenBy(m => m.Email ?? "~").ThenBy(m => m.UserObjectId)
            .Select(ToMemberDto)
            .ToList();
        return Results.Ok(members);
    }

    private static MemberDto ToMemberDto(OrganizationMembership m) =>
        new(m.Id, m.UserObjectId, m.Role, m.Email, m.Origin, m.LastSignInAt, m.IsGlobalAdmin, !m.IsDeleted, m.RevokedReason,
            m.IsDeleted ? m.DeletedAt : null);

    private static async Task<IResult> AddMemberAsync(Guid id, AddMemberRequest request, AppDbContext db, CancellationToken ct)
    {
        if (request.UserObjectId == Guid.Empty || !Enum.IsDefined(request.Role))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["member"] = ["A valid userObjectId and role are required."],
            });
        }

        if (!await db.Organizations.AnyAsync(o => o.Id == id, ct))
        {
            return Results.NotFound();
        }

        if (await db.OrganizationMemberships.AnyAsync(m => m.OrganizationId == id && m.UserObjectId == request.UserObjectId, ct))
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "User is already a member of this organization.");
        }

        var member = new OrganizationMembership { OrganizationId = id, UserObjectId = request.UserObjectId, Role = request.Role };
        db.OrganizationMemberships.Add(member);
        await db.SaveChangesAsync(ct);

        return Results.Created($"/api/v1/organizations/{id}/members/{member.Id}", ToMemberDto(member));
    }
}

public static class OrganizationValidation
{
    public static Dictionary<string, string[]> Validate(string? name, string? countryCode, bool requireAll)
    {
        var errors = new Dictionary<string, string[]>();

        if (name is not null || requireAll)
        {
            var trimmed = name?.Trim() ?? "";
            if (trimmed.Length is < 2 or > Organization.NameMaxLength)
            {
                errors["name"] = [$"Name must be between 2 and {Organization.NameMaxLength} characters."];
            }
        }

        if (countryCode is not null || requireAll)
        {
            var cc = countryCode?.Trim() ?? "";
            if (cc.Length != 2 || !cc.All(char.IsAsciiLetter))
            {
                errors["countryCode"] = ["Country code must be an ISO 3166-1 alpha-2 code."];
            }
        }

        return errors;
    }
}
