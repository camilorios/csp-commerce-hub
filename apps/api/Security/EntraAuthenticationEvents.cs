using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace CspCommerce.Api.Security;

/// <summary>
/// ACCESS-AUTO-02: why Microsoft Entra's access token was rejected, as a stable code the portal can show. Before this,
/// a rejected token answered a bare <c>401</c> (no body, <c>WWW-Authenticate</c> not readable cross-origin) and nothing
/// was logged (<c>Microsoft.AspNetCore</c> logs at Warning), so a customer whose tenant is not synced saw the portal's
/// generic «No se pudo cargar tu perfil» and the logs said nothing.
/// </summary>
public static class EntraTokenRejection
{
    /// <summary>No bearer token in the request.</summary>
    public const string TokenMissing = "TokenMissing";

    /// <summary>The token expired: the portal must get a new one (sign out and in).</summary>
    public const string TokenExpired = "TokenExpired";

    /// <summary>Issued for another API (audience).</summary>
    public const string TokenAudienceInvalid = "TokenAudienceInvalid";

    /// <summary>A v1 token (<c>https://sts.windows.net/{tid}/</c>): the API app must request v2 (requestedAccessTokenVersion = 2).</summary>
    public const string TokenVersionUnsupported = "TokenVersionUnsupported";

    /// <summary>A customer tenant while <c>AllowCustomerTenants</c> (CUSTOMER_SELF_SERVICE) is off.</summary>
    public const string CustomerTenantsDisabled = "CustomerTenantsDisabled";

    /// <summary>
    /// Well-formed token of a tenant that is not the partner's nor a customer synced from Partner Center: same reason as
    /// <see cref="CustomerAccessReason.TenantNotCustomer"/>, so the portal shows the same screen.
    /// </summary>
    public static readonly string TenantNotCustomer = nameof(CustomerAccessReason.TenantNotCustomer);

    /// <summary>
    /// ACCESS-AUTO-03: unknown customer tenant and the user is not a Global Administrator (only one brings the organization
    /// in): same reason as <see cref="CustomerAccessReason.NotGlobalAdmin"/>, so the portal shows the same screen.
    /// </summary>
    public static readonly string NotGlobalAdmin = nameof(CustomerAccessReason.NotGlobalAdmin);

    /// <summary>ACCESS-AUTO-03: as <see cref="NotGlobalAdmin"/> for a token without <c>wids</c> (<see cref="CustomerAccessReason.WidsMissing"/>).</summary>
    public static readonly string WidsMissing = nameof(CustomerAccessReason.WidsMissing);

    /// <summary>
    /// ACCESS-AUTO-03: the tenant is not an organization yet and Partner Center could not be asked whether it is a customer
    /// (error, throttling, timeout). Fail closed; the portal offers to retry.
    /// </summary>
    public const string PartnerCenterUnavailable = "PartnerCenterUnavailable";

    /// <summary>ACCESS-AUTO-03: no <c>scp</c> with the required scope (e.g. an ID token, which has the portal's audience too).</summary>
    public const string TokenScopeMissing = "TokenScopeMissing";

    /// <summary>Anything else (signature, malformed token, not yet valid…).</summary>
    public const string TokenInvalid = "TokenInvalid";

    public const string LoggerCategory = "CspCommerce.Api.Security.EntraAuthentication";

    private static readonly Regex V1Issuer = new(@"^https://sts\.windows\.net/[0-9a-fA-F-]{36}/$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>
    /// What went wrong, and the token's tenant read <b>without validating</b> it: only for the log and to echo back to the
    /// same caller, never to authorize.
    /// </summary>
    public static (string Code, Guid? TenantId, string? Issuer) Classify(Exception? failure, string? rawToken, EntraIdOptions options)
    {
        var (tenantId, issuer) = Peek(rawToken);
        if (string.IsNullOrEmpty(rawToken))
        {
            return (TokenMissing, null, null);
        }
        var code = Unwrap(failure) switch
        {
            EntraTokenRejectedException rejected => rejected.Code,
            SecurityTokenExpiredException => TokenExpired,
            SecurityTokenInvalidAudienceException => TokenAudienceInvalid,
            SecurityTokenInvalidIssuerException => IssuerCode(issuer, tenantId, options),
            _ => TokenInvalid,
        };
        return (code, tenantId, issuer);
    }

    private static string IssuerCode(string? issuer, Guid? tenantId, EntraIdOptions options)
    {
        if (issuer is not null && V1Issuer.IsMatch(issuer))
        {
            return TokenVersionUnsupported;
        }
        // ACCESS-AUTO-03: same exact form as the validator (host, /{guid}/v2.0, the guid is the token's tid).
        var v2 = tenantId is { } tid && EntraIssuer.TryParseTenant(issuer, options.Instance, out var issuerTenant) && issuerTenant == tid;
        if (!v2)
        {
            return TokenInvalid;
        }
        return options.AllowCustomerTenants ? TenantNotCustomer : CustomerTenantsDisabled;
    }

    private static Exception? Unwrap(Exception? failure) =>
        failure is AggregateException { InnerExceptions.Count: > 0 } aggregate ? aggregate.InnerExceptions[0] : failure;

    private static (Guid? TenantId, string? Issuer) Peek(string? rawToken)
    {
        if (string.IsNullOrEmpty(rawToken))
        {
            return (null, null);
        }
        try
        {
            var token = new JsonWebToken(rawToken);
            var tid = token.TryGetPayloadValue<string>(HttpCurrentUser.TenantIdClaim, out var t) && Guid.TryParse(t, out var g) ? g : (Guid?)null;
            return (tid, string.IsNullOrEmpty(token.Issuer) ? null : token.Issuer);
        }
        catch (Exception ex) when (ex is ArgumentException or SecurityTokenException or FormatException or System.Text.Json.JsonException)
        {
            return (null, null);
        }
    }

    /// <summary>The message the portal shows if it does not know the code (Spanish; the portal translates by code).</summary>
    public static string Message(string code) => code switch
    {
        TokenMissing => "Inicia sesión para continuar.",
        TokenExpired => "Tu sesión expiró. Cierra sesión y vuelve a entrar.",
        TokenVersionUnsupported or TokenAudienceInvalid => "La sesión no es válida para este portal. Avisa a tu proveedor.",
        CustomerTenantsDisabled => "El portal de autoservicio no está habilitado para organizaciones cliente.",
        PartnerCenterUnavailable =>
            "No pudimos confirmar con Microsoft Partner Center que tu organización es cliente. Vuelve a intentarlo en unos minutos.",
        TokenScopeMissing => "La sesión no es válida para este portal. Cierra sesión y vuelve a entrar.",
        _ when code == TenantNotCustomer => CustomerAccessRule.Message(CustomerAccessReason.TenantNotCustomer),
        _ when code == NotGlobalAdmin => CustomerAccessRule.Message(CustomerAccessReason.NotGlobalAdmin),
        _ when code == WidsMissing => CustomerAccessRule.Message(CustomerAccessReason.WidsMissing),
        _ => "No pudimos validar tu sesión. Cierra sesión y vuelve a entrar.",
    };

    /// <summary>Whether a <c>scp</c> claim (space-separated) lists <paramref name="scope"/>; always true when no scope is required.</summary>
    public static bool HasScope(System.Security.Claims.ClaimsPrincipal principal, string? scope) =>
        string.IsNullOrWhiteSpace(scope)
        || principal.FindAll("scp").Any(c => c.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(scope.Trim(), StringComparer.Ordinal));

    private static void Reject(TokenValidatedContext context, string code, Guid? tenant)
    {
        // OnAuthenticationFailed does not run for a failure raised here: log it the same way.
        context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(LoggerCategory).LogWarning(
            "Entra token rejected on {Path}: {Code} (tenant {TenantId}, issuer {Issuer}, {Failure})",
            context.Request.Path.Value, code, tenant, (context.SecurityToken as JsonWebToken)?.Issuer, nameof(EntraTokenRejectedException));
        context.Fail(new EntraTokenRejectedException(code));
    }

    internal static string? BearerToken(HttpRequest request)
    {
        var header = request.Headers.Authorization.ToString();
        return header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header["Bearer ".Length..].Trim() : null;
    }

    /// <summary>
    /// Events of the Entra JWT bearer handler: logs each rejected token at Warning with its code and tenant, and answers
    /// the challenge with a ProblemDetails <c>{ code, tenantId }</c> (readable by the portal through CORS).
    /// </summary>
    public static JwtBearerEvents Events(EntraIdOptions options) => new()
    {
        // ACCESS-AUTO-03: after the signature, audience and issuer: the delegated scope, then whether an unknown customer
        // tenant is a customer (live Partner Center lookup, as portal-soporte's OnTokenValidated).
        OnTokenValidated = async context =>
        {
            var principal = context.Principal;
            var tid = principal?.FindFirst(HttpCurrentUser.TenantIdClaim)?.Value;
            Guid? tenant = Guid.TryParse(tid, out var parsed) ? parsed : null;
            if (principal is null || !HasScope(principal, options.RequiredScope))
            {
                Reject(context, TokenScopeMissing, tenant);
                return;
            }
            if (tenant is not { } customer || string.Equals(customer.ToString(), options.TenantId, StringComparison.OrdinalIgnoreCase))
            {
                // The partner's own tenant is never looked up; a missing tid already failed the issuer check.
                return;
            }
            var onboarding = context.HttpContext.RequestServices.GetRequiredService<CustomerTenantOnboarding>();
            var oid = Guid.TryParse(principal.FindFirst(HttpCurrentUser.ObjectIdClaim)?.Value, out var o) ? o : (Guid?)null;
            var correlationId = context.HttpContext.Items[CorrelationIdMiddleware.ItemKey] as string;
            var result = await onboarding.ResolveAsync(customer, CustomerAccessRule.IsGlobalAdmin(principal), oid, correlationId,
                context.HttpContext.RequestAborted);
            switch (result)
            {
                case CustomerTenantLookupResult.NotCustomer:
                    Reject(context, TenantNotCustomer, tenant);
                    break;
                case CustomerTenantLookupResult.Unavailable:
                    Reject(context, PartnerCenterUnavailable, tenant);
                    break;
                case CustomerTenantLookupResult.GlobalAdminRequired:
                    // Same reason /me gives a non-administrator of a known customer, so the portal shows the same screen.
                    Reject(context, CustomerAccessRule.HasWids(principal) ? NotGlobalAdmin : WidsMissing, tenant);
                    break;
            }
        },
        OnAuthenticationFailed = context =>
        {
            var (code, tid, issuer) = Classify(context.Exception, BearerToken(context.Request), options);
            context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(LoggerCategory).LogWarning(
                "Entra token rejected on {Path}: {Code} (tenant {TenantId}, issuer {Issuer}, {Failure})",
                context.Request.Path.Value, code, tid, issuer, Unwrap(context.Exception)?.GetType().Name);
            return Task.CompletedTask;
        },
        OnChallenge = async context =>
        {
            context.HandleResponse();
            var token = BearerToken(context.Request);
            var (code, tid, _) = Classify(context.AuthenticateFailure, token, options);
            context.Response.Headers.WWWAuthenticate = code == TokenMissing ? "Bearer" : $"Bearer error=\"invalid_token\", error_description=\"{code}\"";
            var extensions = new Dictionary<string, object?> { ["code"] = code };
            if (tid is { } tenant)
            {
                extensions["tenantId"] = tenant;
            }
            await Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: Message(code), extensions: extensions)
                .ExecuteAsync(context.HttpContext);
        },
    };
}

/// <summary>ACCESS-AUTO-03: a valid token rejected after validation (scope, tenant not a customer, Partner Center down), with its code.</summary>
public sealed class EntraTokenRejectedException(string code) : SecurityTokenValidationException($"Token rejected: {code}")
{
    public string Code { get; } = code;
}
