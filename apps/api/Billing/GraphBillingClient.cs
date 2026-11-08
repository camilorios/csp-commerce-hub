using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Azure.Core;
using CspCommerce.Api.PartnerCenter;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.Billing;

public sealed class BillingOptions
{
    public const string Section = "Billing";

    /// <summary>Off by default: the Graph permission PartnerBilling.Read.All must be approved first.</summary>
    public bool Enabled { get; set; }

    public string GraphBaseUrl { get; set; } = "https://graph.microsoft.com/v1.0/";

    /// <summary>Margin applied to cost lines with no catalog mapping (e.g. Azure consumption), in percent.</summary>
    public decimal FallbackMarginPercent { get; set; }

    /// <summary>
    /// Optional customer tenant IDs for which statements may be generated (e.g. a test customer). Ingestion,
    /// reconciliation and profitability still cover every customer; empty means statements for all customers.
    /// </summary>
    public string[]? StatementTenantIds { get; set; }

    /// <summary>Monthly automatic import (off by default). See docs/integrations/BILLING-AND-FEL.md.</summary>
    public BillingAutoImportOptions AutoImport { get; set; } = new();

    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>How long Microsoft may take to prepare the asynchronous export before the ingestion gives up.</summary>
    public TimeSpan MaxWait { get; set; } = TimeSpan.FromMinutes(30);

    /// <summary>Hard limit of one ingestion (export + download + processing); past it the attempt is cancelled and fails.</summary>
    public TimeSpan IngestTimeout { get; set; } = TimeSpan.FromMinutes(40);

    /// <summary>
    /// An invoice "Ingesting" with no progress for this long (worker crashed, queue lost, old version) is released as
    /// failed — at start-up, every minute and when the console lists invoices — so the retry button works again.
    /// </summary>
    public TimeSpan StaleIngestAfter { get; set; } = TimeSpan.FromMinutes(45);
}

public sealed record ExportOperation(string Status, TimeSpan? RetryAfter, ReconciliationManifest? Manifest, string? Error);

public sealed record ReconciliationManifest(string? ETag, string RootDirectory, string SasToken, IReadOnlyList<ManifestBlob> Blobs, string? DataFormat);

public sealed record ManifestBlob(string Name, string? PartitionValue);

/// <summary>Billed reconciliation line in Microsoft's file format (attribute names start uppercase).</summary>
public sealed record ReconciliationRecord(
    string? CustomerId, string? CustomerName, string? InvoiceNumber, string? OrderId, string? ProductId, string? SkuId,
    string? AvailabilityId, string? ProductName, string? SubscriptionId, string? ChargeType, string? TermAndBillingCycle,
    decimal? UnitPrice, decimal? EffectiveUnitPrice, decimal? BillableQuantity, decimal? Quantity, decimal? Subtotal,
    decimal? TaxTotal, decimal? Total, string? Currency, DateTimeOffset? ChargeStartDate, DateTimeOffset? ChargeEndDate,
    string? CreditReasonCode, string? ReferenceId);

public interface IGraphBillingClient
{
    Task<Uri> StartBilledExportAsync(string invoiceNumber, CancellationToken ct);
    Task<ExportOperation> GetOperationAsync(Uri operation, CancellationToken ct);
    IAsyncEnumerable<ReconciliationRecord> ReadRecordsAsync(ReconciliationManifest manifest, CancellationToken ct);
}

/// <summary>
/// Microsoft Graph partner billing (billed invoice reconciliation v2): POST export → poll the operation → read the
/// gzip JSON-lines blobs with the manifest's SAS token. Read-only by nature.
/// </summary>
public sealed class GraphBillingClient(IHttpClientFactory factory) : IGraphBillingClient
{
    public const string GraphClient = "GraphBilling";

    /// <summary>Has no logging handlers: blob URLs carry a SAS token that must never reach the logs.</summary>
    public const string BlobClient = "BillingBlobs";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true };

    public async Task<Uri> StartBilledExportAsync(string invoiceNumber, CancellationToken ct)
    {
        var http = factory.CreateClient(GraphClient);
        using var response = await http.PostAsJsonAsync("reports/partners/billing/reconciliation/billed/export",
            new { invoiceId = invoiceNumber, attributeSet = "full" }, Json, ct);
        if (response.StatusCode != HttpStatusCode.Accepted || response.Headers.Location is not { } location)
        {
            throw BillingExportException.FromGraph("solicitar la exportación", response.StatusCode, await GraphErrorCodeAsync(response, ct), invoiceNumber);
        }
        return location;
    }

    public async Task<ExportOperation> GetOperationAsync(Uri operation, CancellationToken ct)
    {
        var http = factory.CreateClient(GraphClient);
        using var response = await http.GetAsync(operation, ct);
        if (response.StatusCode == HttpStatusCode.Gone)
        {
            return new ExportOperation("expired", null, null, "el enlace del manifiesto caducó");
        }
        if (!response.IsSuccessStatusCode)
        {
            throw BillingExportException.FromGraph("consultar el estado de la exportación", response.StatusCode, await GraphErrorCodeAsync(response, ct), null);
        }
        var body = (await response.Content.ReadFromJsonAsync<JsonObject>(Json, ct))!;
        var status = body["status"]?.GetValue<string>() ?? "unknown";
        ReconciliationManifest? manifest = null;
        if (status == "succeeded" && body["resourceLocation"] is JsonObject loc)
        {
            manifest = new ReconciliationManifest(
                loc["eTag"]?.GetValue<string>(),
                loc["rootDirectory"]!.GetValue<string>(),
                loc["sasToken"]!.GetValue<string>(),
                loc["blobs"]!.AsArray().Select(b => new ManifestBlob(b!["name"]!.GetValue<string>(), b["partitionValue"]?.GetValue<string>())).ToList(),
                loc["dataFormat"]?.GetValue<string>());
        }
        return new ExportOperation(status, response.Headers.RetryAfter?.Delta, manifest, body["error"]?["message"]?.GetValue<string>());
    }

    public async IAsyncEnumerable<ReconciliationRecord> ReadRecordsAsync(ReconciliationManifest manifest, [EnumeratorCancellation] CancellationToken ct)
    {
        if (manifest.DataFormat is { } format && !format.Equals("compressedJSON", StringComparison.OrdinalIgnoreCase))
        {
            throw new BillingExportException($"Microsoft entregó la conciliación en un formato no soportado («{format}»); se esperaba compressedJSON.", "format");
        }
        var http = factory.CreateClient(BlobClient);
        foreach (var blob in manifest.Blobs)
        {
            var url = $"{manifest.RootDirectory.TrimEnd('/')}/{Uri.EscapeDataString(blob.Name)}?{manifest.SasToken.TrimStart('?')}";
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
            {
                // Never include the URL: it contains the SAS token.
                throw BillingExportException.FromBlob(blob.Name, response.StatusCode);
            }
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            await using var gzip = new GZipStream(stream, CompressionMode.Decompress);
            using var reader = new StreamReader(gzip);
            var number = 0;
            while (await ReadLineAsync(reader, blob.Name, ct) is { } line)
            {
                number++;
                if (!string.IsNullOrWhiteSpace(line))
                {
                    yield return Parse(line, blob.Name, number);
                }
            }
        }
    }

    /// <summary>A gzip that is not gzip (or is truncated) fails while reading, not while opening.</summary>
    private static async Task<string?> ReadLineAsync(StreamReader reader, string blob, CancellationToken ct)
    {
        try
        {
            return await reader.ReadLineAsync(ct);
        }
        catch (InvalidDataException)
        {
            throw new BillingExportException($"El archivo de conciliación de Microsoft «{blob}» no se pudo descomprimir (gzip dañado o incompleto). Reintenta la ingesta.", "decompress");
        }
    }

    /// <summary>
    /// Lenient: Microsoft turns text attributes into JSON over time (ReferenceId is an object since 2026-06-15), so a
    /// string attribute takes the raw JSON. Anything still unreadable names the blob, line and attribute.
    /// </summary>
    internal static ReconciliationRecord Parse(string line, string blob, int number)
    {
        try
        {
            return JsonSerializer.Deserialize<ReconciliationRecord>(line, ReconciliationFile.Json)
                ?? throw new JsonException("null record");
        }
        catch (JsonException ex)
        {
            throw new BillingExportException(
                $"Microsoft entregó una línea con formato inesperado («{blob}», línea {number}{(string.IsNullOrEmpty(ex.Path) || ex.Path == "$" ? "" : $", atributo {ex.Path.TrimStart('$', '.')}")}).", "format");
        }
    }

    /// <summary>Graph's error code ("Forbidden", "InvoiceNotFound"…) — never the message, which may echo identifiers.</summary>
    private static async Task<string?> GraphErrorCodeAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var body = await response.Content.ReadFromJsonAsync<JsonObject>(Json, ct);
            return body?["error"]?["code"]?.GetValue<string>() is { Length: > 0 and <= 64 } code ? code : null;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }
}

/// <summary>A billing ingestion failure whose message (in Spanish) is shown to Finance as is.</summary>
public sealed class BillingExportException(string message, string kind = "export", int? httpStatus = null) : Exception(message)
{
    /// <summary>Short machine-readable kind for logs: graph-auth, graph-permission, export-timeout, blob-sas…</summary>
    public string Kind { get; } = kind;

    public int? HttpStatus { get; } = httpStatus;

    public static BillingExportException FromGraph(string action, HttpStatusCode status, string? code, string? invoiceNumber)
    {
        var http = (int)status;
        var detail = code is null ? $"HTTP {http}" : $"HTTP {http}, {code}";
        return status switch
        {
            HttpStatusCode.Unauthorized => new($"Microsoft Graph rechazó la autenticación al {action} ({detail}). Revisa la credencial de la aplicación (identidad administrada federada) y su tenant.", "graph-auth", http),
            HttpStatusCode.Forbidden => new($"Microsoft Graph denegó el acceso al {action} ({detail}): a la aplicación le falta el permiso PartnerBilling.Read.All con consentimiento de administrador, o no tiene rol en Partner Center. Mientras tanto, sube el archivo de conciliación.", "graph-permission", http),
            HttpStatusCode.NotFound => new($"Microsoft no encontró {(invoiceNumber is null ? "la exportación" : $"la factura {invoiceNumber}")} al {action} ({detail}). Verifica el número en Partner Center.", "graph-not-found", http),
            HttpStatusCode.TooManyRequests => new($"Microsoft Graph limitó las solicitudes al {action} ({detail}). Reintenta en unos minutos.", "graph-throttled", http),
            _ when http >= 500 => new($"Microsoft Graph no está disponible al {action} ({detail}). Reintenta más tarde.", "graph-unavailable", http),
            _ => new($"Microsoft Graph respondió un error al {action} ({detail}).", "graph-error", http),
        };
    }

    public static BillingExportException FromBlob(string blob, HttpStatusCode status)
    {
        var http = (int)status;
        return status switch
        {
            HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized => new($"Microsoft rechazó la descarga de «{blob}» (HTTP {http}): el enlace SAS caducó o no es válido. Reintenta la ingesta para obtener uno nuevo.", "blob-sas", http),
            HttpStatusCode.NotFound => new($"El archivo «{blob}» de la exportación ya no existe en el almacenamiento de Microsoft (HTTP 404). Reintenta la ingesta.", "blob-missing", http),
            _ => new($"La descarga de «{blob}» desde el almacenamiento de Microsoft falló (HTTP {http}). Reintenta la ingesta.", "blob-error", http),
        };
    }
}

public interface IGraphTokenProvider
{
    ValueTask<string> GetTokenAsync(CancellationToken ct);
}

/// <summary>Microsoft Graph token using the same secretless app credential as Partner Center (federated managed identity).</summary>
public sealed class AzureIdentityGraphTokenProvider(IOptions<PartnerCenterOptions> options) : IGraphTokenProvider
{
    private const string GraphScope = "https://graph.microsoft.com/.default";
    private readonly Lazy<TokenCredential> _credential = new(() => AzureIdentityTokenProvider.CreateCredential(options.Value));

    public async ValueTask<string> GetTokenAsync(CancellationToken ct) =>
        (await _credential.Value.GetTokenAsync(new TokenRequestContext([GraphScope]), ct)).Token;
}

public sealed class GraphAuthHandler(IGraphTokenProvider tokens) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        request.Headers.Authorization = new("Bearer", await tokens.GetTokenAsync(ct));
        return await base.SendAsync(request, ct);
    }
}
