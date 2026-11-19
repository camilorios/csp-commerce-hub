using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.Security;

/// <summary>How the API authenticates callers (<c>Auth:Mode</c>).</summary>
public static class AuthModes
{
    public const string Section = "Auth:Mode";

    /// <summary>Microsoft Entra ID bearer tokens. The default, and the only mode allowed outside Development/Test.</summary>
    public const string Entra = "Entra";

    /// <summary>
    /// Simulated sign-in for local development and E2E tests (Diagnóstico 8): the caller picks one of
    /// <see cref="DevUsers"/> and gets the same claims Entra ID would issue (oid, tid, roles). Never in production.
    /// </summary>
    public const string Dev = "Dev";

    /// <summary>Environments in which <see cref="Dev"/> is accepted; any other environment fails at startup.</summary>
    public static readonly string[] DevAllowedEnvironments = ["Development", "Testing", "Test"];

    /// <summary>Resolves the configured mode and fails closed: unknown values and Dev outside Development/Test throw.</summary>
    public static string Resolve(IConfiguration configuration, IHostEnvironment environment)
    {
        var mode = configuration[Section];
        if (string.IsNullOrWhiteSpace(mode) || string.Equals(mode, Entra, StringComparison.OrdinalIgnoreCase))
        {
            return Entra;
        }
        if (!string.Equals(mode, Dev, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"{Section} must be '{Entra}' or '{Dev}'.");
        }
        if (!DevAllowedEnvironments.Any(environment.IsEnvironment))
        {
            throw new InvalidOperationException(
                $"{Section}={Dev} is only allowed in the {string.Join(", ", DevAllowedEnvironments)} environments, not '{environment.EnvironmentName}'.");
        }
        return Dev;
    }
}

/// <summary>A simulated user for <see cref="AuthModes.Dev"/>. Customer users belong to the seeded demo organization.</summary>
/// <remarks>
/// <c>GlobalAdmin</c> (ACCESS-AUTO-01) puts the Entra role Global Administrator in the simulated <c>wids</c> claim, so the
/// automatic access rule runs as in production.
/// </remarks>
public sealed record DevUser(string Key, Guid ObjectId, string Name, string Email, Guid? TenantId, string[] Roles, string Description,
    bool GlobalAdmin = false);

/// <summary>The fixed users of the simulated sign-in; the development seed gives the customer ones their memberships.</summary>
public static class DevUsers
{
    /// <summary>Entra tenant of the demo customer organization (fictitious).</summary>
    public static readonly Guid CustomerTenantId = Guid.Parse("c0ffee00-0000-4000-8000-00000000c001");

    /// <summary>Template ID of the default Entra "User" role, present in <c>wids</c> for every member user.</summary>
    public const string UserRoleTemplateId = "b79fbf4d-3ef9-4689-8143-76b194e85509";

    public static readonly DevUser PartnerAdmin = new("partner-admin", Guid.Parse("de000000-0000-4000-8000-000000000001"),
        "Ana Admin (partner)", "ana.admin@partner.dev.test", null, [PartnerRoles.PlatformAdmin], "Partner · PlatformAdmin");

    public static readonly DevUser PartnerOperator = new("partner-operator", Guid.Parse("de000000-0000-4000-8000-000000000002"),
        "Óscar Operador (partner)", "oscar.operador@partner.dev.test", null, [PartnerRoles.PartnerOperator], "Partner · PartnerOperator");

    public static readonly DevUser Finance = new("finance", Guid.Parse("de000000-0000-4000-8000-000000000003"),
        "Fernanda Finanzas (partner)", "fernanda.finanzas@partner.dev.test", null, [PartnerRoles.FinanceAnalyst], "Partner · FinanceAnalyst");

    public static readonly DevUser CustomerAdmin = new("customer-admin", Guid.Parse("de000000-0000-4000-8000-000000000011"),
        "Carla Cliente (admin)", "carla@contoso-demo.dev.test", CustomerTenantId, [], "Contoso Demo · Administradora global", GlobalAdmin: true);

    public static readonly DevUser CustomerUser = new("customer-user", Guid.Parse("de000000-0000-4000-8000-000000000012"),
        "Bruno Comprador", "bruno@contoso-demo.dev.test", CustomerTenantId, [], "Contoso Demo · sin rol de Administrador global (acceso denegado)");

    public static readonly DevUser NewCustomerUser = new("customer-new", Guid.Parse("de000000-0000-4000-8000-000000000013"),
        "Nora Nueva", "nora@contoso-demo.dev.test", CustomerTenantId, [], "Contoso Demo · Administradora global nueva (entra automáticamente)",
        GlobalAdmin: true);

    public static readonly IReadOnlyList<DevUser> All = [PartnerAdmin, PartnerOperator, Finance, CustomerAdmin, CustomerUser, NewCustomerUser];

    public static DevUser? Find(string? key) =>
        All.FirstOrDefault(u => string.Equals(u.Key, key?.Trim(), StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Authenticates <c>Authorization: Bearer dev.&lt;user-key&gt;</c> (or the <c>X-Dev-User</c> header) as one of
/// <see cref="DevUsers"/>, emitting Entra's claim names so tenant isolation and role checks run exactly as in production.
/// Only registered when <see cref="AuthModes.Resolve"/> allowed it.
/// </summary>
public sealed class DevAuthHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, IOptions<EntraIdOptions> entra)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Dev";
    public const string TokenPrefix = "dev.";
    public const string UserHeader = "X-Dev-User";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        string? key = null;
        var authorization = Request.Headers.Authorization.ToString();
        if (authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            var token = authorization["Bearer ".Length..].Trim();
            if (!token.StartsWith(TokenPrefix, StringComparison.Ordinal))
            {
                return Task.FromResult(AuthenticateResult.Fail("Not a development token."));
            }
            key = token[TokenPrefix.Length..];
        }
        else if (Request.Headers.TryGetValue(UserHeader, out var header))
        {
            key = header.ToString();
        }
        if (key is null)
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }
        if (DevUsers.Find(key) is not { } user)
        {
            return Task.FromResult(AuthenticateResult.Fail("Unknown development user."));
        }

        var claims = new List<Claim>
        {
            new(HttpCurrentUser.ObjectIdClaim, user.ObjectId.ToString()),
            new(HttpCurrentUser.TenantIdClaim, (user.TenantId?.ToString() ?? entra.Value.TenantId)),
            new("name", user.Name),
            new(MeEndpoints.UserPrincipalNameClaim, user.Email),
        };
        claims.AddRange(user.Roles.Select(r => new Claim("roles", r)));
        if (user.TenantId is not null)
        {
            // Like Entra with groupMembershipClaims=DirectoryRole: every member has the "User" template; admins also theirs.
            claims.Add(new Claim(CustomerAccessRule.WidsClaim, DevUsers.UserRoleTemplateId));
            if (user.GlobalAdmin)
            {
                claims.Add(new Claim(CustomerAccessRule.WidsClaim, CustomerAccessRule.GlobalAdministratorRoleTemplateId));
            }
        }
        var identity = new ClaimsIdentity(claims, SchemeName, "name", "roles");
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }
}

public sealed record DevUserDto(string Key, string Name, string Email, string Description, bool IsPartner);

public static class DevAuthEndpoints
{
    /// <summary>Lists the simulated users for the portal's development sign-in. Only mapped in <see cref="AuthModes.Dev"/>.</summary>
    public static IEndpointRouteBuilder MapDevAuthEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/dev/users", () => DevUsers.All
                .Select(u => new DevUserDto(u.Key, u.Name, u.Email, u.Description, u.TenantId is null)).ToList())
            .AllowAnonymous()
            .ExcludeFromDescription();
        return app;
    }
}
