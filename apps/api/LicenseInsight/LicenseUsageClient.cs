using System.Net;
using System.Text;
using System.Text.Json;
using Azure.Identity;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.LicenseInsight;

public enum LicenseInsightFailure
{
    /// <summary>401/403 from Graph or from the token endpoint: the customer has not consented to the new permissions.</summary>
    ConsentRequired,

    /// <summary>Graph throttled, unavailable or answered something unexpected.</summary>
    Graph,

    /// <summary>The Hub's own credential configuration is incomplete.</summary>
    Configuration,
}

/// <summary>A failed read; the message (Spanish) is safe to store and show to partner staff: no bodies, tokens or names.</summary>
public sealed class LicenseInsightGraphException(string message, LicenseInsightFailure kind, int? httpStatus = null) : Exception(message)
{
    public LicenseInsightFailure Kind { get; } = kind;
    public int? HttpStatus { get; } = httpStatus;

    /// <summary>
    /// AADSTS codes that mean "this tenant has not authorized the app (or its permissions)": app not found in the
    /// directory, consent missing or revoked, service principal disabled.
    /// </summary>
    private static readonly string[] ConsentCodes = ["AADSTS700016", "AADSTS65001", "AADSTS650051", "AADSTS650052", "AADSTS7000112", "AADSTS7000229", "AADSTS500011", "AADSTS90094"];

    public static LicenseInsightGraphException FromGraph(string action, HttpStatusCode status, string? code)
    {
        var http = (int)status;
        var detail = code is null ? $"HTTP {http}" : $"HTTP {http}, {code}";
        return status switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => new(
                $"Microsoft Graph denegó el acceso al {action} ({detail}): el cliente no ha autorizado los permisos Reports.Read.All, User.Read.All y Organization.Read.All de la app del portal. Envía de nuevo el enlace de consentimiento de administrador.",
                LicenseInsightFailure.ConsentRequired, http),
            HttpStatusCode.TooManyRequests => new($"Microsoft Graph limitó las solicitudes al {action} ({detail}). Se reintentará en la próxima ejecución.", LicenseInsightFailure.Graph, http),
            _ when http >= 500 => new($"Microsoft Graph no está disponible al {action} ({detail}).", LicenseInsightFailure.Graph, http),
            _ => new($"Microsoft Graph respondió un error al {action} ({detail}).", LicenseInsightFailure.Graph, http),
        };
    }

    /// <summary>A token request that failed: 401/403 or a consent AADSTS code is ConsentRequired; anything else a credential error.</summary>
    public static LicenseInsightGraphException FromToken(AuthenticationFailedException ex)
    {
        var text = ex.ToString();
        var aadsts = ConsentCodes.FirstOrDefault(c => text.Contains(c, StringComparison.Ordinal));
        var status = (ex.InnerException as Microsoft.Identity.Client.MsalServiceException)?.StatusCode;
        if (aadsts is not null || status is 401 or 403)
        {
            return new($"Entra ID no emitió el token de la app del portal en el tenant del cliente ({aadsts ?? $"HTTP {status}"}): falta el consentimiento de administrador del cliente.",
                LicenseInsightFailure.ConsentRequired, status);
        }
        return new("No se pudo obtener el token de la app del portal en el tenant del cliente. Revisa LicenseInsight:Credential (credencial federada o certificado).",
            LicenseInsightFailure.Configuration, status);
    }
}

public sealed record GraphOrganizationInfo(Guid? Id, string? DisplayName);

/// <summary>What the insight reads from one customer tenant.</summary>
public interface ILicenseUsageClient
{
    /// <summary>A v1.0 usage report (CSV) for the period: getM365AppUserDetail, getEmailActivityUserDetail…</summary>
    Task<IReadOnlyList<UsageReportRow>> GetReportAsync(Guid tenantId, string report, string period, CancellationToken ct);

    /// <summary>The (beta) Copilot usage report; null when it is not available (any failure: Copilot is then not measurable).</summary>
    Task<IReadOnlyList<UsageReportRow>?> TryGetCopilotReportAsync(Guid tenantId, string period, CancellationToken ct);

    Task<IReadOnlyList<GraphLicenseUser>> GetUsersAsync(Guid tenantId, CancellationToken ct);

    Task<IReadOnlyList<GraphSubscribedSku>> GetSubscribedSkusAsync(Guid tenantId, CancellationToken ct);

    Task<GraphOrganizationInfo> GetOrganizationAsync(Guid tenantId, CancellationToken ct);
}

/// <summary>
/// LICENSE-INSIGHT-01: Microsoft Graph app-only in the customer's tenant (same style as <see cref="Billing.GraphBillingClient"/>
/// and <see cref="Gdap.GdapGraphClient"/>). Read-only: only GET requests, and never <c>admin/reportSettings</c> (the Hub never
/// reveals concealed names). Follows <c>@odata.nextLink</c> only on the configured Graph host; reports redirect to a
/// pre-authorized download URL, which HttpClient follows without the Authorization header.
/// </summary>
public sealed class LicenseUsageClient(IHttpClientFactory factory, IOptions<LicenseInsightOptions> options, ILogger<LicenseUsageClient> logger)
    : ILicenseUsageClient
{
    public const string HttpClientName = "GraphLicenseInsight";
    public const string BetaHttpClientName = "GraphLicenseInsightBeta";

    public const string UserSelect = "id,userPrincipalName,displayName,department,jobTitle,city,country,companyName,accountEnabled,assignedLicenses,userType";

    public static readonly string[] Reports = ["getM365AppUserDetail", "getEmailActivityUserDetail", "getTeamsUserActivityUserDetail", "getOffice365ActiveUserDetail"];

    public async Task<IReadOnlyList<UsageReportRow>> GetReportAsync(Guid tenantId, string report, string period, CancellationToken ct)
    {
        if (!Reports.Contains(report, StringComparer.Ordinal) || !LicenseInsightCalculator.Periods.Contains(period, StringComparer.Ordinal))
        {
            throw new ArgumentException("Unknown report or period.", nameof(report));
        }
        var http = factory.CreateClient(HttpClientName);
        using var response = await SendAsync(http, $"reports/{report}(period='{period}')", tenantId, ct);
        await EnsureSuccessAsync(response, $"leer el reporte {report}", ct);
        return UsageCsv.Parse(await response.Content.ReadAsStringAsync(ct));
    }

    public async Task<IReadOnlyList<UsageReportRow>?> TryGetCopilotReportAsync(Guid tenantId, string period, CancellationToken ct)
    {
        try
        {
            var http = factory.CreateClient(BetaHttpClientName);
            using var response = await SendAsync(http, $"reports/getMicrosoft365CopilotUsageUserDetail(period='{period}')?$format=text/csv", tenantId, ct);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogInformation("Copilot usage report not available for tenant {TenantId}: HTTP {Status}", tenantId, (int)response.StatusCode);
                return null;
            }
            return UsageCsv.Parse(await response.Content.ReadAsStringAsync(ct));
        }
        catch (Exception ex) when (ex is HttpRequestException or FormatException or LicenseInsightGraphException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogInformation("Copilot usage report not available for tenant {TenantId}: {Error}", tenantId, ex.GetType().Name);
            return null;
        }
    }

    public async Task<IReadOnlyList<GraphLicenseUser>> GetUsersAsync(Guid tenantId, CancellationToken ct)
    {
        var users = new List<GraphLicenseUser>();
        await foreach (var u in PagesAsync(tenantId, $"users?$select={UserSelect}&$top=999", "leer los usuarios", ct))
        {
            if (ParseUser(u) is { } user)
            {
                users.Add(user);
            }
        }
        return users;
    }

    public async Task<IReadOnlyList<GraphSubscribedSku>> GetSubscribedSkusAsync(Guid tenantId, CancellationToken ct)
    {
        var skus = new List<GraphSubscribedSku>();
        await foreach (var s in PagesAsync(tenantId, "subscribedSkus", "leer las licencias (subscribedSkus)", ct))
        {
            if (ParseSku(s) is { } sku)
            {
                skus.Add(sku);
            }
        }
        return skus;
    }

    public async Task<GraphOrganizationInfo> GetOrganizationAsync(Guid tenantId, CancellationToken ct)
    {
        await foreach (var o in PagesAsync(tenantId, "organization?$select=id,displayName", "leer la organización", ct))
        {
            return new GraphOrganizationInfo(Guid.TryParse(Text(o, "id"), out var id) ? id : null, Text(o, "displayName"));
        }
        return new GraphOrganizationInfo(null, null);
    }

    private async IAsyncEnumerable<JsonElement> PagesAsync(Guid tenantId, string first, string action, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var http = factory.CreateClient(HttpClientName);
        var host = http.BaseAddress?.Host;
        string? next = first;
        for (var page = 0; next is not null; page++)
        {
            if (page >= Math.Max(1, options.Value.MaxPages))
            {
                throw new LicenseInsightGraphException($"Microsoft Graph devolvió más de {options.Value.MaxPages} páginas al {action}; se descartó la lectura.", LicenseInsightFailure.Graph);
            }
            if (Uri.TryCreate(next, UriKind.Absolute, out var absolute) && !string.Equals(absolute.Host, host, StringComparison.OrdinalIgnoreCase))
            {
                throw new LicenseInsightGraphException($"Microsoft Graph devolvió un enlace de página en otro host al {action}; se descartó la lectura.", LicenseInsightFailure.Graph);
            }
            using var response = await SendAsync(http, next, tenantId, ct);
            await EnsureSuccessAsync(response, action, ct);
            using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            if (doc.RootElement.TryGetProperty("value", out var values) && values.ValueKind == JsonValueKind.Array)
            {
                foreach (var v in values.EnumerateArray())
                {
                    yield return v.Clone();
                }
            }
            next = doc.RootElement.TryGetProperty("@odata.nextLink", out var link) && link.ValueKind == JsonValueKind.String ? link.GetString() : null;
        }
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient http, string uri, Guid tenantId, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Options.Set(LicenseInsightAuthHandler.TenantKey, tenantId);
        return await http.SendAsync(request, ct);
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, string action, CancellationToken ct)
    {
        if (!response.IsSuccessStatusCode)
        {
            throw LicenseInsightGraphException.FromGraph(action, response.StatusCode, await ErrorCodeAsync(response, ct));
        }
    }

    internal static GraphLicenseUser? ParseUser(JsonElement u)
    {
        var upn = Text(u, "userPrincipalName");
        if (string.IsNullOrWhiteSpace(upn))
        {
            return null;
        }
        var licenses = new List<GraphAssignedLicense>();
        if (u.TryGetProperty("assignedLicenses", out var assigned) && assigned.ValueKind == JsonValueKind.Array)
        {
            foreach (var l in assigned.EnumerateArray())
            {
                if (!Guid.TryParse(Text(l, "skuId"), out var skuId))
                {
                    continue;
                }
                var disabled = new List<Guid>();
                if (l.TryGetProperty("disabledPlans", out var plans) && plans.ValueKind == JsonValueKind.Array)
                {
                    disabled.AddRange(plans.EnumerateArray().Select(p => Guid.TryParse(p.GetString(), out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty));
                }
                licenses.Add(new GraphAssignedLicense(skuId, disabled));
            }
        }
        return new GraphLicenseUser(upn, Text(u, "displayName"), Text(u, "department"), Text(u, "jobTitle"), Text(u, "city"), Text(u, "country"),
            Text(u, "companyName"), u.TryGetProperty("accountEnabled", out var enabled) && enabled.ValueKind == JsonValueKind.True,
            Text(u, "userType"), licenses);
    }

    internal static GraphSubscribedSku? ParseSku(JsonElement s)
    {
        if (!Guid.TryParse(Text(s, "skuId"), out var skuId) || Text(s, "skuPartNumber") is not { Length: > 0 } part)
        {
            return null;
        }
        var prepaid = s.TryGetProperty("prepaidUnits", out var pu) && pu.ValueKind == JsonValueKind.Object ? pu : default;
        var plans = new List<GraphServicePlan>();
        if (s.TryGetProperty("servicePlans", out var sp) && sp.ValueKind == JsonValueKind.Array)
        {
            foreach (var p in sp.EnumerateArray())
            {
                if (Guid.TryParse(Text(p, "servicePlanId"), out var id))
                {
                    plans.Add(new GraphServicePlan(id, Text(p, "servicePlanName") ?? "", Text(p, "appliesTo")));
                }
            }
        }
        return new GraphSubscribedSku(skuId, part, Text(s, "appliesTo"), Text(s, "capabilityStatus"),
            Int(prepaid, "enabled"), Int(prepaid, "suspended"), Int(prepaid, "warning"), Int(s, "consumedUnits"), plans);
    }

    private static string? Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int Int(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : 0;

    /// <summary>Graph's error code only — never the message, which may echo identifiers.</summary>
    private static async Task<string?> ErrorCodeAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            return doc.RootElement.TryGetProperty("error", out var e) && Text(e, "code") is { Length: > 0 and <= 64 } code ? code : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>RFC 4180 CSV of the Graph usage reports (UTF-8 with BOM, quoted fields, CRLF), as PowerShell Import-Csv reads it.</summary>
public static class UsageCsv
{
    public static IReadOnlyList<UsageReportRow> Parse(string text)
    {
        var records = ReadRecords(text.TrimStart('\uFEFF'));
        if (records.Count == 0)
        {
            return [];
        }
        var header = records[0].Select(h => h.Trim()).ToArray();
        var rows = new List<UsageReportRow>(records.Count - 1);
        foreach (var fields in records.Skip(1))
        {
            if (fields.Count == 1 && fields[0].Length == 0)
            {
                continue;
            }
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < header.Length; i++)
            {
                values.TryAdd(header[i], i < fields.Count ? fields[i] : "");
            }
            rows.Add(new UsageReportRow(values));
        }
        return rows;
    }

    private static List<List<string>> ReadRecords(string text)
    {
        var records = new List<List<string>>();
        var fields = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        quoted = false;
                    }
                }
                else
                {
                    field.Append(c);
                }
                continue;
            }
            switch (c)
            {
                case '"':
                    quoted = true;
                    break;
                case ',':
                    fields.Add(field.ToString());
                    field.Clear();
                    break;
                case '\r':
                    break;
                case '\n':
                    fields.Add(field.ToString());
                    field.Clear();
                    records.Add(fields);
                    fields = [];
                    break;
                default:
                    field.Append(c);
                    break;
            }
        }
        if (field.Length > 0 || fields.Count > 0)
        {
            fields.Add(field.ToString());
            records.Add(fields);
        }
        return records;
    }
}
