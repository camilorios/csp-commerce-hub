using CspCommerce.Api.Domain;
using CspCommerce.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Security;

public sealed record MyOrganizationDto(Guid Id, string Name, OrganizationRole Role);

public sealed record MeDto(Guid? ObjectId, string? Name, bool IsPartnerStaff, IReadOnlyList<string> PartnerRoles, IReadOnlyList<MyOrganizationDto> Organizations);

public static class MeEndpoints
{
    /// <summary>The caller's identity and memberships, used by the UI to build navigation. Authorization is still enforced per endpoint.</summary>
    public static IEndpointRouteBuilder MapMeEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/me", async (HttpContext http, ICurrentUser user, AppDbContext db, CancellationToken ct) =>
        {
            var orgs = await db.OrganizationMemberships.AsNoTracking()
                .Where(m => m.UserObjectId == user.ObjectId)
                .Join(db.Organizations, m => m.OrganizationId, o => o.Id, (m, o) => new { o.Id, o.Name, m.Role })
                .OrderBy(x => x.Name)
                .ToListAsync(ct);
            var roles = Security.PartnerRoles.All.Where(http.User.IsInRole).ToList();
            return Results.Ok(new MeDto(user.ObjectId, http.User.Identity?.Name, user.IsPartnerStaff, roles,
                orgs.Select(o => new MyOrganizationDto(o.Id, o.Name, o.Role)).ToList()));
        }).WithTags("Identity");
        return app;
    }
}
