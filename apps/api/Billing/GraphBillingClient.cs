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
    public TimeSpan MaxWait { get; set; } = TimeSpan.FromMinutes(30);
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
            throw new BillingExportException($"Export request returned HTTP {(int)response.StatusCode}.");
        }
        return location;
    }

    public async Task<ExportOperation> GetOperationAsync(Uri operation, CancellationToken ct)
    {
        var http = factory.CreateClient(GraphClient);
        using var response = await http.GetAsync(operation, ct);
        if (response.StatusCode == HttpStatusCode.Gone)
        {
            return new ExportOperation("expired", null, null, "The manifest link expired; request a new export.");
        }
        if (!response.IsSuccessStatusCode)
        {
            throw new BillingExportException($"Operation status returned HTTP {(int)response.StatusCode}.");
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
            throw new BillingExportException($"Unsupported reconciliation data format '{format}'.");
        }
        var http = factory.CreateClient(BlobClient);
        foreach (var blob in manifest.Blobs)
        {
            var url = $"{manifest.RootDirectory.TrimEnd('/')}/{Uri.EscapeDataString(blob.Name)}?{manifest.SasToken.TrimStart('?')}";
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
            {
                // Never include the URL: it contains the SAS token.
                throw new BillingExportException($"Downloading reconciliation file '{blob.Name}' returned HTTP {(int)response.StatusCode}.");
            }
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            await using var gzip = new GZipStream(stream, CompressionMode.Decompress);
            using var reader = new StreamReader(gzip);
            while (await reader.ReadLineAsync(ct) is { } line)
            {
                if (!string.IsNullOrWhiteSpace(line))
                {
                    // Lenient: Microsoft turns text attributes into JSON over time (ReferenceId since 2026-06-15).
                    yield return JsonSerializer.Deserialize<ReconciliationRecord>(line, ReconciliationFile.Json)!;
                }
            }
        }
    }
}

public sealed class BillingExportException(string message) : Exception(message);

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
