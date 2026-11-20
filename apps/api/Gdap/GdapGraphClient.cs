using System.Globalization;
using System.Net;
using System.Text.Json;
using CspCommerce.Api.Billing;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.Gdap;

public sealed class GdapOptions
{
    public const string Section = "Gdap";

    /// <summary>
    /// Off by default: reading needs the Graph application permission DelegatedAdminRelationship.Read.All with admin
    /// consent in the partner tenant. While off, nothing calls Graph and the portal hides the GDAP card and column.
    /// </summary>
    public bool Enabled { get; set; }

    public string GraphBaseUrl { get; set; } = "https://graph.microsoft.com/v1.0/";

    /// <summary>An active relationship ending within this many days (and not extending automatically) is "por vencer".</summary>
    public int ExpiringDays { get; set; } = 30;

    /// <summary>Past this age without a successful read, every customer shows "Sin verificar" (the read runs with the daily customer sync).</summary>
    public int StaleAfterHours { get; set; } = 72;

    /// <summary>Safety limit of pages (300 relationships each) per read.</summary>
    public int MaxPages { get; set; } = 60;
}

/// <summary>A delegated admin relationship as Microsoft Graph returns it (only the fields the Hub uses).</summary>
public sealed record GraphGdapRelationship(
    string Id, Guid? CustomerTenantId, string? DisplayName, string Status, DateTimeOffset? ActivatedAt, DateTimeOffset? EndsAt, string? AutoExtendDuration);

public interface IGdapGraphClient
{
    Task<IReadOnlyList<GraphGdapRelationship>> ListRelationshipsAsync(CancellationToken ct);
}

/// <summary>A failed read of Microsoft Graph; the message is safe to store and show to partner staff.</summary>
public sealed class GdapReadException(string message) : Exception(message);

/// <summary>
/// GDAP-01: reads <c>tenantRelationships/delegatedAdminRelationships</c> with the same secretless app credential and
/// <see cref="GraphAuthHandler"/> as billing (federated managed identity). Read-only; follows <c>@odata.nextLink</c> only
/// on the Graph host it was configured with.
/// </summary>
public sealed class GdapGraphClient(IHttpClientFactory factory, IOptions<GdapOptions> options) : IGdapGraphClient
{
    public const string HttpClientName = "GraphGdap";
    public const string FirstPage = "tenantRelationships/delegatedAdminRelationships?$top=300";

    public async Task<IReadOnlyList<GraphGdapRelationship>> ListRelationshipsAsync(CancellationToken ct)
    {
        var http = factory.CreateClient(HttpClientName);
        var host = http.BaseAddress?.Host;
        var result = new List<GraphGdapRelationship>();
        string? next = FirstPage;
        for (var page = 0; next is not null; page++)
        {
            if (page >= Math.Max(1, options.Value.MaxPages))
            {
                throw new GdapReadException($"Microsoft Graph devolvió más de {options.Value.MaxPages} páginas de relaciones GDAP; se descartó la lectura.");
            }
            if (Uri.TryCreate(next, UriKind.Absolute, out var absolute) && !string.Equals(absolute.Host, host, StringComparison.OrdinalIgnoreCase))
            {
                throw new GdapReadException("Microsoft Graph devolvió un enlace de página en otro host; se descartó la lectura.");
            }
            using var response = await http.GetAsync(next, ct);
            if (!response.IsSuccessStatusCode)
            {
                throw new GdapReadException(Describe(response.StatusCode, await ErrorCodeAsync(response, ct)));
            }
            using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            if (doc.RootElement.TryGetProperty("value", out var values) && values.ValueKind == JsonValueKind.Array)
            {
                foreach (var r in values.EnumerateArray())
                {
                    if (Parse(r) is { } relationship)
                    {
                        result.Add(relationship);
                    }
                }
            }
            next = doc.RootElement.TryGetProperty("@odata.nextLink", out var link) && link.ValueKind == JsonValueKind.String ? link.GetString() : null;
        }
        return result;
    }

    internal static GraphGdapRelationship? Parse(JsonElement r)
    {
        var id = Text(r, "id");
        if (string.IsNullOrWhiteSpace(id) || id.Length > Domain.GdapRelationship.GraphIdMaxLength)
        {
            return null;
        }
        Guid? tenant = r.TryGetProperty("customer", out var customer) && customer.ValueKind == JsonValueKind.Object &&
            Guid.TryParse(Text(customer, "tenantId"), out var t) ? t : null;
        var status = (Text(r, "status") ?? "unknown").ToLowerInvariant();
        return new GraphGdapRelationship(
            id,
            tenant,
            Truncate(Text(r, "displayName"), Domain.GdapRelationship.DisplayNameMaxLength),
            Truncate(status, Domain.GdapRelationship.StatusMaxLength)!,
            Date(r, "activatedDateTime"),
            Date(r, "endDateTime"),
            Truncate(Text(r, "autoExtendDuration"), Domain.GdapRelationship.DurationMaxLength));
    }

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>
    /// A Graph date in UTC, at the precision the database keeps. Graph writes up to 7 fractional digits (100 ns) and PostgreSQL
    /// timestamptz keeps 6 (1 µs): without truncating, every re-read differed from the stored value in the last digit, so an
    /// unchanged relationship was rewritten and audited again on every sync (API-PG-01).
    /// </summary>
    private static DateTimeOffset? Date(JsonElement e, string name) =>
        DateTimeOffset.TryParse(Text(e, name), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? ToStoredPrecision(d.ToUniversalTime()) : null;

    internal static DateTimeOffset ToStoredPrecision(DateTimeOffset d) => d.AddTicks(-(d.Ticks % TimeSpan.TicksPerMicrosecond));

    private static string? Truncate(string? s, int max) => s is null ? null : s.Length > max ? s[..max] : s;

    private static string Describe(HttpStatusCode status, string? code)
    {
        var http = (int)status;
        var detail = code is null ? $"HTTP {http}" : $"HTTP {http}, {code}";
        return status switch
        {
            HttpStatusCode.Unauthorized => $"Microsoft Graph rechazó la autenticación al leer las relaciones GDAP ({detail}).",
            HttpStatusCode.Forbidden => $"Microsoft Graph denegó el acceso a las relaciones GDAP ({detail}): falta el permiso DelegatedAdminRelationship.Read.All con consentimiento de administrador.",
            HttpStatusCode.TooManyRequests => $"Microsoft Graph limitó las solicitudes al leer las relaciones GDAP ({detail}).",
            _ when http >= 500 => $"Microsoft Graph no está disponible al leer las relaciones GDAP ({detail}).",
            _ => $"Microsoft Graph respondió un error al leer las relaciones GDAP ({detail}).",
        };
    }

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
