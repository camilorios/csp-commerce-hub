using CspCommerce.Api.Domain;
using CspCommerce.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Security;

public sealed record MyOrganizationDto(Guid Id, string Name, OrganizationRole Role);

/// <summary>Optional features that are on, so the UI only shows their sections when the API serves them.</summary>
/// <param name="LicenseInsight">LICENSE-INSIGHT-01: <c>LicenseInsight:Enabled</c> (the endpoints answer 404 without it).</param>
public sealed record MeFeaturesDto(bool LicenseInsight);

/// <summary>
/// The caller's identity. <c>Access</c> (ACCESS-AUTO-01) says, for users of customer tenants, whether the automatic rule
/// let them in and why not; null for the partner's own tenant.
/// </summary>
public sealed record MeDto(
    Guid? ObjectId, string? Name, Guid? TenantId, bool IsHomeTenant, bool IsPartnerStaff, IReadOnlyList<string> PartnerRoles,
    IReadOnlyList<MyOrganizationDto> Organizations, CustomerAccessDto? Access, MeFeaturesDto? Features = null);

public static class MeEndpoints
{
    public const string UserPrincipalNameClaim = "preferred_username";

    /// <summary>The caller's identity and memberships, used by the UI to build navigation. Authorization is still enforced per endpoint.</summary>
    public static IEndpointRouteBuilder MapMeEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/me", MeAsync).Produces<MeDto>().WithTags("Identity");
        return app;
    }

    private static async Task<IResult> MeAsync(HttpContext http, ICurrentUser user, AppDbContext db, CustomerAccessService access,
        Microsoft.Extensions.Options.IOptions<LicenseInsight.LicenseInsightOptions> licenseInsight, CancellationToken ct)
    {
        // ACCESS-AUTO-01: the middleware already applied the rule for this request; evaluate here only if it did not run.
        var decision = http.Items.TryGetValue(CustomerAccessMiddleware.ItemKey, out var item)
            ? item as CustomerAccessDto
            : await access.EnsureAsync(http.User, user, ct);
        var orgs = await db.OrganizationMemberships.AsNoTracking()
            .Where(m => m.UserObjectId == user.ObjectId)
            .Join(db.Organizations, m => m.OrganizationId, o => o.Id, (m, o) => new { o.Id, o.Name, m.Role })
            .OrderBy(x => x.Name)
            .ToListAsync(ct);
        var roles = Security.PartnerRoles.All.Where(http.User.IsInRole).ToList();
        if (decision is null or { Granted: true })
        {
            await RememberEmailAsync(http, user, db, ct);
        }

        return Results.Ok(new MeDto(user.ObjectId, http.User.Identity?.Name, user.TenantId, user.IsHomeTenant, user.IsPartnerStaff, roles,
            decision is { Granted: false } ? [] : orgs.Select(o => new MyOrganizationDto(o.Id, o.Name, o.Role)).ToList(), decision,
            new MeFeaturesDto(licenseInsight.Value.Enabled)));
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
}
