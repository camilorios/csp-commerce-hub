using System.Security.Cryptography.X509Certificates;
using Azure.Core;
using Azure.Identity;
using CspCommerce.Api.Security;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.LicenseInsight;

/// <summary>How the portal app proves its identity when it asks for an app-only token in a customer tenant.</summary>
public enum LicenseInsightCredentialMode
{
    /// <summary>
    /// Recommended (default), secretless: a federated identity credential on the portal app trusts the API's managed
    /// identity; the managed identity's token for <c>api://AzureADTokenExchange</c> is the client assertion.
    /// </summary>
    FederatedManagedIdentity,

    /// <summary>A certificate of the portal app (file or the machine's certificate store). Never a secret in the code.</summary>
    Certificate,
}

public sealed class LicenseInsightCredentialOptions
{
    public LicenseInsightCredentialMode Mode { get; set; } = LicenseInsightCredentialMode.FederatedManagedIdentity;

    /// <summary>The multi-tenant portal app (ed6c0188-… in dev). Empty: <c>Authentication:EntraId:Audience</c> (the portal with one app).</summary>
    public string? ClientId { get; set; }

    /// <summary>Client ID of the API's user-assigned managed identity. Empty: <c>PartnerCenter:ManagedIdentityClientId</c>.</summary>
    public string? ManagedIdentityClientId { get; set; }

    /// <summary>Certificate mode: path of a PFX/PEM file mounted in the container (e.g. from Key Vault).</summary>
    public string? CertificatePath { get; set; }

    /// <summary>Certificate mode: password of the PFX, from configuration (Key Vault reference / secret), never in the code.</summary>
    public string? CertificatePassword { get; set; }

    /// <summary>Certificate mode, alternative to the path: thumbprint in the CurrentUser\My store.</summary>
    public string? CertificateThumbprint { get; set; }
}

public sealed class LicenseInsightScheduleOptions
{
    /// <summary>Weekly read of every Active organization with an active portal (only with LicenseInsight:Enabled).</summary>
    public bool Enabled { get; set; } = true;

    public DayOfWeek DayOfWeek { get; set; } = DayOfWeek.Monday;

    /// <summary>Hour (UTC) from which the week's runs are queued. 11:00 UTC is 05:00 in Guatemala.</summary>
    public int HourUtc { get; set; } = 11;

    public TimeSpan CheckInterval { get; set; } = TimeSpan.FromMinutes(30);
}

/// <summary>LICENSE-INSIGHT-01 (phase 1): license and usage insight of each customer tenant, read app-only from Microsoft Graph.</summary>
public sealed class LicenseInsightOptions
{
    public const string Section = "LicenseInsight";

    /// <summary>
    /// Off by default. Needs the application permissions Reports.Read.All, User.Read.All and Organization.Read.All on the
    /// portal app, consented by each customer (docs/integrations/LICENSE-INSIGHT.md). While off nothing calls Graph and the
    /// endpoints answer 404.
    /// </summary>
    public bool Enabled { get; set; }

    public string GraphBaseUrl { get; set; } = "https://graph.microsoft.com/v1.0/";

    /// <summary>Only for the Copilot usage report (beta).</summary>
    public string GraphBetaBaseUrl { get; set; } = "https://graph.microsoft.com/beta/";

    /// <summary>
    /// Read the (beta) Copilot usage report. On by default (Alber, 30/11/2026); it can be turned off by configuration. When
    /// the beta endpoint fails, Copilot is marked as not measurable and the run goes on.
    /// </summary>
    public bool IncludeCopilot { get; set; } = true;

    /// <summary>Report window: D7, D30, D90 or D180.</summary>
    public string Period { get; set; } = "D30";

    /// <summary>Include disabled accounts in the per-user analysis (the script's -IncludeDisabled). Off by default.</summary>
    public bool IncludeDisabled { get; set; }

    /// <summary>Safety limit of pages (999 users each) per read.</summary>
    public int MaxPages { get; set; } = 200;

    /// <summary>A run "Running" longer than this (replica stopped) is closed as failed so it can be relaunched.</summary>
    public TimeSpan StaleRunAfter { get; set; } = TimeSpan.FromHours(2);

    public LicenseInsightCredentialOptions Credential { get; set; } = new();

    public LicenseInsightScheduleOptions Schedule { get; set; } = new();
}

/// <summary>App-only Microsoft Graph token of the portal app in a customer tenant.</summary>
public interface ILicenseInsightTokenProvider
{
    ValueTask<string> GetTokenAsync(Guid tenantId, CancellationToken ct);
}

/// <summary>
/// client_credentials in the customer's tenant with the portal app: a federated credential with the API's managed identity
/// (default) or a certificate. One <see cref="TokenCredential"/> per tenant (Azure.Identity caches its tokens).
/// </summary>
public sealed class AzureIdentityLicenseInsightTokenProvider(
    IOptions<LicenseInsightOptions> options, IOptions<EntraIdOptions> entra, IOptions<PartnerCenter.PartnerCenterOptions> partnerCenter)
    : ILicenseInsightTokenProvider
{
    public const string GraphScope = "https://graph.microsoft.com/.default";
    public const string FederationAudience = "api://AzureADTokenExchange/.default";

    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, TokenCredential> _credentials = new();
    private readonly Lazy<ManagedIdentityCredential?> _managedIdentity = new(() =>
        ResolveManagedIdentityClientId(options.Value, partnerCenter.Value) is { } id
            ? new ManagedIdentityCredential(ManagedIdentityId.FromUserAssignedClientId(id))
            : null);

    public static string? ResolveClientId(LicenseInsightOptions o, EntraIdOptions entra) =>
        !string.IsNullOrWhiteSpace(o.Credential.ClientId) ? o.Credential.ClientId.Trim()
        : !string.IsNullOrWhiteSpace(entra.Audience) ? entra.Audience.Trim()
        : null;

    public static string? ResolveManagedIdentityClientId(LicenseInsightOptions o, PartnerCenter.PartnerCenterOptions pc) =>
        !string.IsNullOrWhiteSpace(o.Credential.ManagedIdentityClientId) ? o.Credential.ManagedIdentityClientId.Trim()
        : !string.IsNullOrWhiteSpace(pc.ManagedIdentityClientId) ? pc.ManagedIdentityClientId.Trim()
        : null;

    public async ValueTask<string> GetTokenAsync(Guid tenantId, CancellationToken ct)
    {
        var credential = _credentials.GetOrAdd(tenantId, Create);
        try
        {
            return (await credential.GetTokenAsync(new TokenRequestContext([GraphScope]), ct)).Token;
        }
        catch (AuthenticationFailedException ex)
        {
            throw LicenseInsightGraphException.FromToken(ex);
        }
    }

    private TokenCredential Create(Guid tenantId)
    {
        var o = options.Value;
        var clientId = ResolveClientId(o, entra.Value)
            ?? throw new LicenseInsightGraphException("Falta LicenseInsight:Credential:ClientId (la app del portal).", LicenseInsightFailure.Configuration);
        var tenant = tenantId.ToString();
        switch (o.Credential.Mode)
        {
            case LicenseInsightCredentialMode.Certificate:
                if (!string.IsNullOrWhiteSpace(o.Credential.CertificatePath))
                {
                    return new ClientCertificateCredential(tenant, clientId, X509CertificateLoader.LoadPkcs12FromFile(
                        o.Credential.CertificatePath, o.Credential.CertificatePassword));
                }
                if (!string.IsNullOrWhiteSpace(o.Credential.CertificateThumbprint))
                {
                    using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
                    store.Open(OpenFlags.ReadOnly);
                    var cert = store.Certificates.Find(X509FindType.FindByThumbprint, o.Credential.CertificateThumbprint.Trim(), validOnly: false)
                        .FirstOrDefault()
                        ?? throw new LicenseInsightGraphException("No se encontró el certificado de LicenseInsight:Credential:CertificateThumbprint.", LicenseInsightFailure.Configuration);
                    return new ClientCertificateCredential(tenant, clientId, cert);
                }
                throw new LicenseInsightGraphException("El modo Certificate necesita LicenseInsight:Credential:CertificatePath o CertificateThumbprint.", LicenseInsightFailure.Configuration);
            default:
                var mi = _managedIdentity.Value
                    ?? throw new LicenseInsightGraphException("Falta LicenseInsight:Credential:ManagedIdentityClientId (identidad administrada de la API).", LicenseInsightFailure.Configuration);
                return new ClientAssertionCredential(tenant, clientId,
                    async token => (await mi.GetTokenAsync(new TokenRequestContext([FederationAudience]), token)).Token);
        }
    }
}

/// <summary>Adds the customer tenant's app-only token; the tenant travels in the request options.</summary>
public sealed class LicenseInsightAuthHandler(ILicenseInsightTokenProvider tokens) : DelegatingHandler
{
    public static readonly HttpRequestOptionsKey<Guid> TenantKey = new("cspch.license-insight.tenant");

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (!request.Options.TryGetValue(TenantKey, out var tenant) || tenant == Guid.Empty)
        {
            throw new InvalidOperationException("License insight request without a customer tenant.");
        }
        request.Headers.Authorization = new("Bearer", await tokens.GetTokenAsync(tenant, ct));
        return await base.SendAsync(request, ct);
    }
}
