using System.Collections.Immutable;
using System.Security.Claims;
using CspCommerce.Api.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.Security;

/// <summary>
/// Entra tenants whose users may sign in: the partner's own tenant plus every customer tenant synced from
/// Partner Center. Cached and refreshed periodically so token validation does not hit the database per request.
/// </summary>
public interface ICustomerTenantDirectory
{
    bool IsCustomerTenant(Guid tenantId);
}

/// <summary>
/// Customer tenants allowed to sign in, refreshed in the background (Diagnóstico BE-04): token validation only reads an
/// immutable snapshot, so no request ever blocks on the database or on a lock.
/// </summary>
public sealed class CustomerTenantDirectory : ICustomerTenantDirectory
{
    private ImmutableHashSet<Guid> _tenants = [];

    public bool IsCustomerTenant(Guid tenantId) => Volatile.Read(ref _tenants).Contains(tenantId);

    public void Replace(IEnumerable<Guid> tenants) => Volatile.Write(ref _tenants, tenants.ToImmutableHashSet());

    /// <summary>ACCESS-AUTO-03: a customer organization created by the live lookup is accepted at once, before the next refresh.</summary>
    public void Add(Guid tenantId) => ImmutableInterlocked.Update(ref _tenants, set => set.Add(tenantId));

    public async Task RefreshAsync(AppDbContext db, CancellationToken ct) =>
        Replace(await db.Organizations.AsNoTracking()
            .Where(o => o.PartnerCenterTenantId != null)
            .Select(o => o.PartnerCenterTenantId!.Value)
            .ToListAsync(ct));
}

/// <summary>Loads the customer tenant directory at startup and every few minutes; a customer sync also triggers it.</summary>
public sealed class CustomerTenantDirectoryRefresher(
    CustomerTenantDirectory directory, IServiceScopeFactory scopes, TimeProvider clock, ILogger<CustomerTenantDirectoryRefresher> logger)
    : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);
    private readonly SemaphoreSlim _wake = new(0);

    /// <summary>Asks for an immediate refresh, e.g. after a customer sync.</summary>
    public void RequestRefresh() => _wake.Release();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<AppDbContext>>();
                await using var db = new AppDbContext(options, new SystemActor("tenant-directory"), clock);
                await directory.RefreshAsync(db, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Keep the previous snapshot; the next tick retries.
                logger.LogError(ex, "Refreshing the customer tenant directory failed");
            }
            await _wake.WaitAsync(Interval, stoppingToken);
        }
    }
}

public static partial class EntraIssuer
{
    [System.Text.RegularExpressions.GeneratedRegex("^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$")]
    private static partial System.Text.RegularExpressions.Regex TenantGuid();

    /// <summary>
    /// ACCESS-AUTO-03 (same as portal-soporte's <c>ValidadorEmisor</c>): the tenant of a v2 issuer, only when the issuer is
    /// exactly <c>https://{host of Instance}/{guid}/v2.0</c>: https, the instance's host and default port, no user info,
    /// query, fragment, trailing slash or other path, and the GUID in its 8-4-4-4-12 form.
    /// </summary>
    public static bool TryParseTenant(string? issuer, string instance, out Guid tenantId)
    {
        tenantId = Guid.Empty;
        if (!Uri.TryCreate(instance, UriKind.Absolute, out var expected) || expected.Scheme != Uri.UriSchemeHttps
            || !Uri.TryCreate(issuer, UriKind.Absolute, out var uri))
        {
            return false;
        }
        if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0
            || !string.Equals(uri.Host, expected.Host, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        // The raw string too: Uri would otherwise forgive "https://host:443/…", "/./" segments or escaped characters.
        var prefix = $"https://{expected.Host}/";
        if (!issuer!.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !issuer.EndsWith("/v2.0", StringComparison.Ordinal))
        {
            return false;
        }
        var tenantPart = issuer[prefix.Length..^"/v2.0".Length];
        return TenantGuid().IsMatch(tenantPart) && Guid.TryParseExact(tenantPart, "D", out tenantId);
    }

    /// <summary>
    /// Accepts only exact v2 issuers (<see cref="TryParseTenant"/>) whose tenant is the token's own <c>tid</c>, and only for
    /// the partner tenant or, with <see cref="EntraIdOptions.AllowCustomerTenants"/>, a known customer tenant. With
    /// <paramref name="liveLookup"/> (ACCESS-AUTO-03, Partner Center on) an unknown tenant passes here and is decided right
    /// after the signature, in <c>OnTokenValidated</c>, by <see cref="CustomerTenantOnboarding"/>. Anything else is rejected.
    /// </summary>
    public static bool IsAllowed(string issuer, string? tokenTenantId, EntraIdOptions options, ICustomerTenantDirectory customers, bool liveLookup = false)
    {
        if (!TryParseTenant(issuer, options.Instance, out var tenantId)
            || !Guid.TryParse(tokenTenantId, out var tid) || tid != tenantId)
        {
            return false;
        }
        return string.Equals(tenantId.ToString(), options.TenantId, StringComparison.OrdinalIgnoreCase)
            || (options.AllowCustomerTenants && (customers.IsCustomerTenant(tenantId) || liveLookup));
    }

    /// <summary>The token's <c>tid</c> claim (the JWT bearer handler produces <see cref="Microsoft.IdentityModel.JsonWebTokens.JsonWebToken"/>; any other type has none: rejected).</summary>
    public static string? TenantOf(Microsoft.IdentityModel.Tokens.SecurityToken? token) => token switch
    {
        Microsoft.IdentityModel.JsonWebTokens.JsonWebToken jwt => jwt.TryGetPayloadValue<string>(HttpCurrentUser.TenantIdClaim, out var t) ? t : null,
        _ => null,
    };
}

/// <summary>
/// Partner app roles are only trusted from the partner's own tenant. A customer's administrator could otherwise
/// assign themselves "PlatformAdmin" on the enterprise application in their own tenant.
/// </summary>
public sealed class PartnerRoleClaimsTransformation(IOptions<EntraIdOptions> options) : IClaimsTransformation
{
    public Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
    {
        var home = options.Value.TenantId;
        foreach (var identity in principal.Identities)
        {
            // Fail closed (Diagnóstico P0-05): roles only count for authenticated identities of the home tenant; one
            // without a tid claim (e.g. a future scheme) never keeps partner roles.
            var tid = identity.FindFirst(HttpCurrentUser.TenantIdClaim)?.Value;
            if (identity.IsAuthenticated && !string.Equals(tid, home, StringComparison.OrdinalIgnoreCase))
            {
                foreach (var role in identity.FindAll(identity.RoleClaimType).ToList())
                {
                    identity.RemoveClaim(role);
                }
            }
        }
        return Task.FromResult(principal);
    }
}
