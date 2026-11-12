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

    /// <summary>Application ID URI of the API registration, e.g. <c>api://csp-commerce-hub-dev</c>.</summary>
    [Required]
    public string Audience { get; set; } = "";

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
        services.AddTransient<Microsoft.AspNetCore.Authentication.IClaimsTransformation, PartnerRoleClaimsTransformation>();
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<Microsoft.Extensions.Options.IOptions<EntraIdOptions>, ICustomerTenantDirectory>((jwt, entra, customers) =>
            {
                var o = entra.Value;
                // Multi-tenant: signing keys and metadata from the "organizations" endpoint; issuer checked explicitly below.
                jwt.Authority = $"{o.Instance.TrimEnd('/')}/{(o.AllowCustomerTenants ? "organizations" : o.TenantId)}/v2.0";
                jwt.Audience = o.Audience;
                // Keep Entra claim names (oid, tid, roles) instead of legacy SOAP claim URIs.
                jwt.MapInboundClaims = false;
                jwt.TokenValidationParameters.RoleClaimType = "roles";
                jwt.TokenValidationParameters.NameClaimType = "name";
                jwt.TokenValidationParameters.ValidateIssuer = true;
                jwt.TokenValidationParameters.IssuerValidator = (issuer, _, _) =>
                    EntraIssuer.IsAllowed(issuer, o, customers)
                        ? issuer
                        : throw new Microsoft.IdentityModel.Tokens.SecurityTokenInvalidIssuerException($"Issuer is not an allowed tenant.");
            });

        services.AddAuthorizationBuilder()
            // Every endpoint requires an authenticated caller unless it explicitly opts out.
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build())
            .AddPolicy(Policies.PartnerStaff, p => p.RequireRole(PartnerRoles.All))
            .AddPolicy(Policies.ManageOrganizations, p => p.RequireRole(PartnerRoles.PlatformAdmin, PartnerRoles.PartnerOperator))
            .AddPolicy(Policies.PlatformAdmin, p => p.RequireRole(PartnerRoles.PlatformAdmin))
            .AddPolicy(Policies.ManageCatalog, p => p.RequireRole(PartnerRoles.PlatformAdmin, PartnerRoles.PartnerOperator))
            .AddPolicy(Policies.ManageFinance, p => p.RequireRole(PartnerRoles.PlatformAdmin, PartnerRoles.FinanceAnalyst));

        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUser, HttpCurrentUser>();

        var permitPerMinute = configuration.GetValue("RateLimiting:PermitPerMinute", 120);
        var accessRequestsPerHour = configuration.GetValue("RateLimiting:AccessRequestPerHour", 5);
        var supportChatPerHour = configuration.GetValue("RateLimiting:SupportChatPerHour", 60);
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            // The access request form notifies the partner: a few sends per user and hour (on top of the global limit).
            o.AddPolicy(RateLimitPolicies.AccessRequest, ctx => RateLimitPartition.GetFixedWindowLimiter(
                ctx.User.FindFirst(HttpCurrentUser.ObjectIdClaim)?.Value ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "anonymous",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = accessRequestsPerHour, Window = TimeSpan.FromHours(1), QueueLimit = 0 }));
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
    public const string AccessRequest = "access-request";
    public const string SupportChat = "support-chat";
}
