using System.ComponentModel.DataAnnotations;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;

namespace CspCommerce.Api.Security;

public sealed class EntraIdOptions
{
    public const string Section = "Authentication:EntraId";

    [Required, Url]
    public string Instance { get; set; } = "https://login.microsoftonline.com/";

    /// <summary>Partner's Entra tenant ID. Customer users are B2B guests or use a multi-tenant app (decided in ADR 0004).</summary>
    [Required]
    public string TenantId { get; set; } = "";

    /// <summary>
    /// Audience of the access tokens the API accepts: the client ID (v2 tokens) of the app registration the portal asks the
    /// token for. ACCESS-AUTO-03 (single app): the portal's own client ID, since the portal asks for a token for itself
    /// (<c>api://{portal-client-id}/access_as_user</c>); before it, the separate API app (<c>260de6b2-…</c> in dev).
    /// </summary>
    [Required]
    public string Audience { get; set; } = "";

    /// <summary>
    /// ACCESS-AUTO-03: other audiences accepted for a while, e.g. the old API app (<c>260de6b2-…</c>) so partner staff with a
    /// session from before the move keep working. Empty by default; remove it once nobody uses the old app (Bicep
    /// <c>acceptLegacyApiAudience=false</c>).
    /// </summary>
    public string[] AdditionalAudiences { get; set; } = [];

    /// <summary>
    /// ACCESS-AUTO-03: delegated scope every access token must carry in <c>scp</c> (default <c>access_as_user</c>). With one
    /// app the portal's ID tokens have the same audience as its access tokens; an ID token has no <c>scp</c>, so it is
    /// rejected (<c>TokenScopeMissing</c>). Empty turns the check off.
    /// </summary>
    public string RequiredScope { get; set; } = "access_as_user";

    /// <summary>Every accepted audience: <see cref="Audience"/> plus <see cref="AdditionalAudiences"/>, without blanks or repeats.</summary>
    public IReadOnlyList<string> ValidAudiences() =>
        new[] { Audience }.Concat(AdditionalAudiences ?? []).Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => a.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>
    /// Multi-tenant sign-in for customers' own Entra users. Tokens are still accepted only from the partner tenant or a
    /// customer tenant synced from Partner Center, and partner roles are only trusted from the partner tenant.
    /// </summary>
    public bool AllowCustomerTenants { get; set; }
}

public static class SecurityServiceCollectionExtensions
{
    public static IServiceCollection AddPlatformSecurity(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        // Fails at startup when the simulated sign-in is configured outside Development/Test (Diagnóstico 8).
        var authMode = AuthModes.Resolve(configuration, environment);

        services.AddOptions<EntraIdOptions>()
            .Bind(configuration.GetSection(EntraIdOptions.Section))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        if (authMode == AuthModes.Dev)
        {
            services.AddAuthentication(DevAuthHandler.SchemeName)
                .AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, DevAuthHandler>(DevAuthHandler.SchemeName, _ => { });
        }
        else
        {
            services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                .AddJwtBearer();
        }
        services.AddSingleton<CustomerTenantDirectory>();
        services.AddSingleton<ICustomerTenantDirectory>(sp => sp.GetRequiredService<CustomerTenantDirectory>());
        services.AddSingleton<CustomerTenantDirectoryRefresher>();
        services.AddHostedService(sp => sp.GetRequiredService<CustomerTenantDirectoryRefresher>());
        // ACCESS-AUTO-03: unknown customer tenants are looked up live in Partner Center while they sign in.
        services.AddSingleton<CustomerTenantOnboarding>();
        services.AddTransient<Microsoft.AspNetCore.Authentication.IClaimsTransformation, PartnerRoleClaimsTransformation>();
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<Microsoft.Extensions.Options.IOptions<EntraIdOptions>, ICustomerTenantDirectory, CustomerTenantOnboarding>((jwt, entra, customers, onboarding) =>
            {
                var o = entra.Value;
                // Multi-tenant: signing keys and metadata from the "organizations" endpoint; issuer checked explicitly below.
                jwt.Authority = $"{o.Instance.TrimEnd('/')}/{(o.AllowCustomerTenants ? "organizations" : o.TenantId)}/v2.0";
                jwt.Audience = o.Audience;
                // ACCESS-AUTO-03: the portal's own app and, while migrating, the old API app.
                jwt.TokenValidationParameters.ValidAudiences = o.ValidAudiences();
                // Keep Entra claim names (oid, tid, roles) instead of legacy SOAP claim URIs.
                jwt.MapInboundClaims = false;
                jwt.TokenValidationParameters.RoleClaimType = "roles";
                jwt.TokenValidationParameters.NameClaimType = "name";
                jwt.TokenValidationParameters.ValidateIssuer = true;
                // ACCESS-AUTO-03: exact v2 issuer whose tenant is the token's tid; an unknown customer tenant passes only
                // when it can be looked up in Partner Center (decided in OnTokenValidated).
                jwt.TokenValidationParameters.IssuerValidator = (issuer, token, _) =>
                    EntraIssuer.IsAllowed(issuer, EntraIssuer.TenantOf(token), o, customers, onboarding.LiveLookupEnabled)
                        ? issuer
                        : throw new Microsoft.IdentityModel.Tokens.SecurityTokenInvalidIssuerException($"Issuer is not an allowed tenant.");
                // ACCESS-AUTO-02: a rejected token is logged (code + tenant) and answered with ProblemDetails { code, tenantId }.
                jwt.Events = EntraTokenRejection.Events(o);
            });

        services.AddAuthorizationBuilder()
            // Every endpoint requires an authenticated caller unless it explicitly opts out.
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build())
            .AddPolicy(Policies.PartnerStaff, p => p.RequireRole(PartnerRoles.All))
            .AddPolicy(Policies.ManageOrganizations, p => p.RequireRole(PartnerRoles.PlatformAdmin, PartnerRoles.PartnerOperator))
            .AddPolicy(Policies.PlatformAdmin, p => p.RequireRole(PartnerRoles.PlatformAdmin))
            .AddPolicy(Policies.ManageCatalog, p => p.RequireRole(PartnerRoles.PlatformAdmin, PartnerRoles.PartnerOperator))
            .AddPolicy(Policies.ManageFinance, p => p.RequireRole(PartnerRoles.PlatformAdmin, PartnerRoles.FinanceAnalyst))
            .AddPolicy(Policies.CustomerGlobalAdmin, p => p.RequireAuthenticatedUser().AddRequirements(new CustomerGlobalAdminRequirement()));
        services.AddSingleton<IAuthorizationHandler, CustomerGlobalAdminHandler>();

        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUser, HttpCurrentUser>();

        // ACCESS-AUTO-01: customer administrators get in automatically (Global Administrator of a synced customer tenant).
        services.AddOptions<CustomerAccessOptions>().Bind(configuration.GetSection(CustomerAccessOptions.Section));
        services.AddMemoryCache();
        services.AddSingleton<CustomerAccessService>();

        var permitPerMinute = configuration.GetValue("RateLimiting:PermitPerMinute", 120);
        var supportChatPerHour = configuration.GetValue("RateLimiting:SupportChatPerHour", 60);
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            // Every chat message may call the model: a per-user hourly cap on top of the global limit.
            o.AddPolicy(RateLimitPolicies.SupportChat, ctx => RateLimitPartition.GetFixedWindowLimiter(
                ctx.User.FindFirst(HttpCurrentUser.ObjectIdClaim)?.Value ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "anonymous",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = supportChatPerHour, Window = TimeSpan.FromHours(1), QueueLimit = 0 }));
            o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
            {
                // Partition by authenticated user, falling back to client IP.
                var key = ctx.User.FindFirst(HttpCurrentUser.ObjectIdClaim)?.Value
                    ?? ctx.Connection.RemoteIpAddress?.ToString()
                    ?? "anonymous";
                return RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = permitPerMinute,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                });
            });
        });

        return services;
    }
}

/// <summary>Named rate limiting policies for endpoints that need a tighter limit than the global one.</summary>
public static class RateLimitPolicies
{
    public const string SupportChat = "support-chat";
}
