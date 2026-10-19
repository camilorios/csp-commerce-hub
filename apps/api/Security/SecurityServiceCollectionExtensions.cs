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
}

public static class SecurityServiceCollectionExtensions
{
    public static IServiceCollection AddPlatformSecurity(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<EntraIdOptions>()
            .Bind(configuration.GetSection(EntraIdOptions.Section))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer();
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<Microsoft.Extensions.Options.IOptions<EntraIdOptions>>((jwt, entra) =>
            {
                var o = entra.Value;
                jwt.Authority = $"{o.Instance.TrimEnd('/')}/{o.TenantId}/v2.0";
                jwt.Audience = o.Audience;
                // Keep Entra claim names (oid, roles) instead of legacy SOAP claim URIs.
                jwt.MapInboundClaims = false;
                jwt.TokenValidationParameters.RoleClaimType = "roles";
                jwt.TokenValidationParameters.NameClaimType = "name";
                jwt.TokenValidationParameters.ValidateIssuer = true;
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
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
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
