using System.Net;
using System.Net.Http.Json;
using CspCommerce.Api.Billing;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Operations;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CspCommerce.Api.Tests;

/// <summary>
/// BILL-01 (dev, invoice G188699687): "Registrar factura" → "Ingiriendo…" forever with 0 lines and no error. Every way
/// the Graph path can fail must end the invoice in Failed with a Spanish message and a correlation reference, an
/// invoice stuck "Ingesting" without progress is released so the retry works (no 409), and the console sees the stage.
/// Microsoft Graph and its SAS blobs are the in-memory fake; nothing reaches Microsoft.
/// </summary>
public sealed class GraphIngestionResilienceTests : IDisposable
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;
    private readonly ApiFactory _factory;
    private readonly TestUser _finance = TestUser.Finance();

    public GraphIngestionResilienceTests() => _factory = new ApiFactory();

    public void Dispose() => _factory.Dispose();

    private static object Record(object? referenceId, string invoice = BillingFixtures.Invoice, object? subtotal = null) => new Dictionary<string, object?>
    {
        ["CustomerId"] = BillingFixtures.TenantA.ToString(),
        ["CustomerName"] = "Cliente A",
        ["InvoiceNumber"] = invoice,
        ["ProductId"] = "CFQ7TTC0LH18",
        ["SkuId"] = "0001",
        ["ChargeType"] = "new",
        ["UnitPrice"] = 6m,
        ["EffectiveUnitPrice"] = 6m,
        ["BillableQuantity"] = 10m,
        ["Subtotal"] = subtotal ?? 60m,
        ["Total"] = subtotal ?? 60m,
        ["Currency"] = "USD",
        ["ReferenceId"] = referenceId,
    };

    private async Task<(HttpClient Finance, PartnerInvoiceDto Invoice)> RegisterAsync(ApiFactory? factory = null, string number = BillingFixtures.Invoice)
    {
        var finance = (factory ?? _factory).CreateClientAs(_finance);
        var created = await finance.PostAsJsonAsync("/api/v1/billing/invoices", new RegisterInvoiceRequest(number), Json);
        return (finance, (await created.Content.ReadFromJsonAsync<PartnerInvoiceDto>(Json))!);
    }

    private static async Task<PartnerInvoiceDto> CurrentAsync(HttpClient finance, Guid id) =>
        (await finance.GetFromJsonAsync<List<PartnerInvoiceDto>>("/api/v1/billing/invoices", Json))!.Single(x => x.Id == id);

    private static async Task<PartnerInvoiceDto> FinishedAsync(HttpClient finance, Guid id)
    {
        for (var i = 0; i < 300; i++)
        {
            var current = await CurrentAsync(finance, id);
            if (current.IngestStatus is not InvoiceIngestStatus.Ingesting)
            {
                return current;
            }
            await Task.Delay(50);
        }
        throw new TimeoutException("Ingestion did not finish.");
    }

    private async Task<PartnerInvoiceDto> IngestAndWaitAsync(ApiFactory? factory = null)
    {
        var (finance, invoice) = await RegisterAsync(factory);
        Assert.Equal(HttpStatusCode.Accepted, (await finance.PostAsync($"/api/v1/billing/invoices/{invoice.Id}/ingest", null)).StatusCode);
        return await FinishedAsync(finance, invoice.Id);
    }

    private static void AssertFailedWith(PartnerInvoiceDto invoice, string expected)
    {
        Assert.True(invoice.IngestStatus == InvoiceIngestStatus.Failed, $"{invoice.IngestStatus}: {invoice.Error}");
        Assert.Contains(expected, invoice.Error);
        Assert.Matches(@"\(ref\. [0-9a-f]{8}\)$", invoice.Error);
        Assert.Equal(invoice.CorrelationRef, System.Text.RegularExpressions.Regex.Match(invoice.Error!, "ref\\. ([0-9a-f]{8})").Groups[1].Value);
        Assert.Null(invoice.IngestStage);
        Assert.DoesNotContain("SUPER-SECRET", invoice.Error);
    }

    [Fact]
    public async Task ReferenceId_AsJsonObject_OrText_IsIngested()
    {
        _factory.PartnerCenter.ReconciliationRecords.Add(Record(new { osId = "ab12Cdef-GiJ3-ab12-Cdef-ab12CdefGiJ3", id = "ab12CdefGiJ3", v = 2 }));
        _factory.PartnerCenter.ReconciliationRecords.Add(Record("legacy-text-reference"));
        _factory.PartnerCenter.ReconciliationRecords.Add(Record(null));

        var invoice = await IngestAndWaitAsync();

        Assert.True(invoice.IngestStatus == InvoiceIngestStatus.Ingested, $"{invoice.IngestStatus}: {invoice.Error}");
        Assert.Equal(3, invoice.LineCount);
        Assert.Equal(3, invoice.IngestProcessedLines);
        Assert.Null(invoice.Error);
        var references = await _factory.WithDbAsync(db => db.ReconciliationLines.Select(l => l.ReferenceId).ToListAsync());
        Assert.Contains(references, r => r!.StartsWith("{\"osId\""));
        Assert.Contains("legacy-text-reference", references);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "PartnerBilling.Read.All")]
    [InlineData(HttpStatusCode.Unauthorized, "rechazó la autenticación")]
    [InlineData(HttpStatusCode.NotFound, "no encontró la factura G016907411")]
    [InlineData(HttpStatusCode.TooManyRequests, "limitó las solicitudes")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "no está disponible")]
    public async Task ExportRequest_Rejected_FailsWithSpanishReason_AndCanBeRetried(HttpStatusCode status, string expected)
    {
        _factory.PartnerCenter.ReconciliationRecords.Add(Record("r"));
        _factory.PartnerCenter.ExportRequestStatus = status;
        var (finance, invoice) = await RegisterAsync();

        await finance.PostAsync($"/api/v1/billing/invoices/{invoice.Id}/ingest", null);
        var failed = await FinishedAsync(finance, invoice.Id);

        AssertFailedWith(failed, expected);
        Assert.Contains($"HTTP {(int)status}", failed.Error);
        Assert.DoesNotContain("tenant 0000", failed.Error); // Graph's message is not echoed, only its code

        // The permission was granted: the same button works again (no 409) and the invoice ingests.
        _factory.PartnerCenter.ExportRequestStatus = null;
        Assert.Equal(HttpStatusCode.Accepted, (await finance.PostAsync($"/api/v1/billing/invoices/{invoice.Id}/ingest", null)).StatusCode);
        var retried = await FinishedAsync(finance, invoice.Id);
        Assert.Equal(InvoiceIngestStatus.Ingested, retried.IngestStatus);
        Assert.Null(retried.Error);
        Assert.NotEqual(failed.CorrelationRef, retried.CorrelationRef); // every attempt has its own correlation id
    }

    [Fact]
    public async Task AsynchronousExport_ThatNeverFinishes_TimesOut()
    {
        using var factory = new ApiFactory { Settings = new() { ["Billing:MaxWait"] = "00:00:00.300", ["Billing:PollInterval"] = "00:00:00.020" } };
        factory.PartnerCenter.ExportRunningPolls = int.MaxValue;
        factory.PartnerCenter.ReconciliationRecords.Add(Record("r"));

        AssertFailedWith(await IngestAndWaitAsync(factory), "no terminó de preparar la exportación");
    }

    [Fact]
    public async Task HungIngestion_IsCancelledByTheHardTimeout()
    {
        // MaxWait would allow an hour; the attempt's own limit stops it.
        using var factory = new ApiFactory
        {
            Settings = new() { ["Billing:MaxWait"] = "01:00:00", ["Billing:PollInterval"] = "00:00:00.020", ["Billing:IngestTimeout"] = "00:00:00.400" },
        };
        factory.PartnerCenter.ExportRunningPolls = int.MaxValue;

        AssertFailedWith(await IngestAndWaitAsync(factory), "superó el tiempo máximo");
    }

    [Fact]
    public async Task ExportFailed_AndManifestExpired_FailWithReason()
    {
        _factory.PartnerCenter.ExportStatusAfterRunning = "failed";
        AssertFailedWith(await IngestAndWaitAsync(), "no pudo generar la exportación");

        _factory.PartnerCenter.ExportStatusAfterRunning = "succeeded";
        _factory.PartnerCenter.OperationStatus = HttpStatusCode.Gone;
        var (finance, invoice) = await RegisterAsync(number: "G000000777");
        await finance.PostAsync($"/api/v1/billing/invoices/{invoice.Id}/ingest", null);
        AssertFailedWith(await FinishedAsync(finance, invoice.Id), "caducó");
    }

    [Fact]
    public async Task ExpiredSasUrl_FailsWithReason_WithoutLeakingTheToken()
    {
        _factory.PartnerCenter.ReconciliationRecords.Add(Record("r"));
        _factory.PartnerCenter.BlobStatus = HttpStatusCode.Forbidden;

        var failed = await IngestAndWaitAsync();

        AssertFailedWith(failed, "el enlace SAS caducó");
        Assert.Contains("part-0001.json.gz", failed.Error);
    }

    [Fact]
    public async Task CorruptGzip_FailsWithDecompressionReason()
    {
        _factory.PartnerCenter.BlobBody = [0x1f, 0x8b, 0x08, 0x00, 0xde, 0xad, 0xbe, 0xef, 0x00, 0x01, 0x02, 0x03, 0x04];

        AssertFailedWith(await IngestAndWaitAsync(), "no se pudo descomprimir");
    }

    [Fact]
    public async Task UnreadableLine_NamesBlobLineAndAttribute()
    {
        _factory.PartnerCenter.ReconciliationRecords.Add(Record("r"));
        _factory.PartnerCenter.ReconciliationRecords.Add(Record("r", subtotal: "no-es-un-número"));

        var failed = await IngestAndWaitAsync();

        AssertFailedWith(failed, "formato inesperado");
        Assert.Contains("línea 2", failed.Error);
        Assert.Contains("Subtotal", failed.Error);
        Assert.Equal(0, await _factory.WithDbAsync(db => db.ReconciliationLines.CountAsync())); // all or nothing
    }

    [Fact]
    public async Task Progress_ShowsTheExportWait_WithACorrelationReference()
    {
        using var factory = new ApiFactory { Settings = new() { ["Billing:PollInterval"] = "00:00:00.020" } };
        factory.PartnerCenter.ExportRunningPolls = int.MaxValue;
        factory.PartnerCenter.ReconciliationRecords.Add(Record("r"));
        var (finance, invoice) = await RegisterAsync(factory);

        var accepted = (await (await finance.PostAsync($"/api/v1/billing/invoices/{invoice.Id}/ingest", null)).Content.ReadFromJsonAsync<PartnerInvoiceDto>(Json))!;
        Assert.Equal(InvoiceIngestStage.Queued, accepted.IngestStage);

        PartnerInvoiceDto current = accepted;
        for (var i = 0; i < 200 && current.IngestStage != InvoiceIngestStage.WaitingForExport; i++)
        {
            await Task.Delay(25);
            current = await CurrentAsync(finance, invoice.Id);
        }
        Assert.Equal((InvoiceIngestStatus.Ingesting, InvoiceIngestStage.WaitingForExport), (current.IngestStatus, current.IngestStage));
        Assert.Matches("^[0-9a-f]{8}$", current.CorrelationRef);
        Assert.NotNull(current.IngestProgressAt);
        // A running ingestion is still protected against a double start.
        Assert.Equal(HttpStatusCode.Conflict, (await finance.PostAsync($"/api/v1/billing/invoices/{invoice.Id}/ingest", null)).StatusCode);

        factory.PartnerCenter.ExportRunningPolls = 0; // Microsoft finishes the export
        var done = await FinishedAsync(finance, invoice.Id);
        Assert.Equal(InvoiceIngestStatus.Ingested, done.IngestStatus);
        Assert.Null(done.IngestStage);
        Assert.Equal(current.CorrelationRef, done.CorrelationRef);
    }

    /// <summary>Seeds an invoice left "Ingesting" by an older version, owned by this live instance (so owner recovery skips it).</summary>
    private async Task<Guid> SeedStuckAsync(string number, TimeSpan age, bool legacyRow)
    {
        var owner = _factory.Services.GetRequiredService<AppInstance>().Id;
        var id = await _factory.WithDbAsync(async db =>
        {
            var invoice = new PartnerInvoice
            {
                InvoiceNumber = number,
                IngestStatus = InvoiceIngestStatus.Ingesting,
                OwnerInstanceId = owner,
                IngestStage = legacyRow ? null : InvoiceIngestStage.WaitingForExport,
                IngestAttemptId = legacyRow ? null : Guid.NewGuid(),
            };
            db.PartnerInvoices.Add(invoice);
            await db.SaveChangesAsync();
            return invoice.Id;
        });
        var at = DateTimeOffset.UtcNow - age;
        await _factory.WithDbAsync(db => legacyRow
            // A row from before the progress columns: only UpdatedAt tells its age.
            ? db.PartnerInvoices.Where(i => i.Id == id).ExecuteUpdateAsync(s => s.SetProperty(i => i.UpdatedAt, at).SetProperty(i => i.CreatedAt, at))
            : db.PartnerInvoices.Where(i => i.Id == id).ExecuteUpdateAsync(s => s.SetProperty(i => i.IngestProgressAt, at)));
        return id;
    }

    [Fact]
    public async Task StuckInvoice_FromAnOlderVersion_IsReleasedWhenListed_AndRetryIngestsIt()
    {
        _factory.PartnerCenter.ReconciliationRecords.Add(Record(new { osId = "x", id = "y", v = 2 }));
        var stuck = await SeedStuckAsync(BillingFixtures.Invoice, TimeSpan.FromHours(3), legacyRow: true);
        var fresh = await SeedStuckAsync("G000000888", TimeSpan.FromMinutes(5), legacyRow: false);
        var finance = _factory.CreateClientAs(_finance);

        var released = await CurrentAsync(finance, stuck);
        Assert.Equal(InvoiceIngestStatus.Failed, released.IngestStatus);
        Assert.StartsWith(StaleIngestion.Message, released.Error);
        Assert.Contains("45 min", released.Error);
        Assert.Equal(InvoiceIngestStatus.Ingesting, (await CurrentAsync(finance, fresh)).IngestStatus); // still running: untouched

        Assert.Equal(HttpStatusCode.Accepted, (await finance.PostAsync($"/api/v1/billing/invoices/{stuck}/ingest", null)).StatusCode);
        var retried = await FinishedAsync(finance, stuck);
        Assert.True(retried.IngestStatus == InvoiceIngestStatus.Ingested, $"{retried.IngestStatus}: {retried.Error}");
        Assert.Equal(60m, retried.TotalCharges);
    }

    [Fact]
    public async Task StuckInvoice_RetryIsAllowedDirectly_NotA409()
    {
        _factory.PartnerCenter.ReconciliationRecords.Add(Record("r"));
        var stuck = await SeedStuckAsync(BillingFixtures.Invoice, TimeSpan.FromHours(1), legacyRow: false);
        var finance = _factory.CreateClientAs(_finance);

        Assert.Equal(HttpStatusCode.Accepted, (await finance.PostAsync($"/api/v1/billing/invoices/{stuck}/ingest", null)).StatusCode);
        Assert.Equal(InvoiceIngestStatus.Ingested, (await FinishedAsync(finance, stuck)).IngestStatus);
    }

    [Fact]
    public async Task StuckInvoice_IsReleasedByRecovery_EvenWhenItsOwnerIsAlive()
    {
        var stuck = await SeedStuckAsync("G000000901", TimeSpan.FromMinutes(50), legacyRow: false);
        var fresh = await SeedStuckAsync("G000000902", TimeSpan.FromMinutes(10), legacyRow: false);
        var owner = _factory.Services.GetRequiredService<AppInstance>().Id;

        var result = await _factory.WithDbAsync(db => StartupRecovery.RecoverAsync(db, TimeProvider.System, CancellationToken.None, owner, TimeSpan.FromMinutes(45)));

        Assert.InRange(result.Invoices, 0, 1); // the host's own minute recovery may have released it first
        await _factory.WithDbAsync(async db =>
        {
            var released = await db.PartnerInvoices.SingleAsync(i => i.Id == stuck);
            Assert.Equal(InvoiceIngestStatus.Failed, released.IngestStatus);
            Assert.StartsWith(StaleIngestion.Message, released.Error);
            Assert.Matches(@"\(ref\. [0-9a-f]{8}\)$", released.Error);
            Assert.Equal(InvoiceIngestStatus.Ingesting, (await db.PartnerInvoices.SingleAsync(i => i.Id == fresh)).IngestStatus);
            return 0;
        });
    }

    [Fact]
    public async Task OrphanedInvoice_GetsTheSpanishRestartReason()
    {
        var id = await _factory.WithDbAsync(async db =>
        {
            var invoice = new PartnerInvoice { InvoiceNumber = "G000000903", IngestStatus = InvoiceIngestStatus.Ingesting, OwnerInstanceId = Guid.NewGuid() };
            db.PartnerInvoices.Add(invoice);
            await db.SaveChangesAsync();
            return invoice.Id;
        });

        await _factory.WithDbAsync(db => StartupRecovery.RecoverAsync(db, TimeProvider.System, CancellationToken.None, Guid.NewGuid()));

        var invoice = await _factory.WithDbAsync(db => db.PartnerInvoices.SingleAsync(i => i.Id == id));
        Assert.Equal((InvoiceIngestStatus.Failed, StartupRecovery.InvoiceReason), (invoice.IngestStatus, invoice.Error));
    }

    [Fact]
    public void Describe_MapsTokenAndNetworkFailures_ToSpanish()
    {
        var o = new BillingOptions();
        Assert.Contains("token de Microsoft Graph", BillingService.Describe(new Azure.Identity.AuthenticationFailedException("AADSTS700016"), false, o).Message);
        Assert.Contains("token de Microsoft Graph", BillingService.Describe(new Azure.Identity.CredentialUnavailableException("no MI"), false, o).Message);
        Assert.Contains("No se pudo conectar", BillingService.Describe(new HttpRequestException("dns"), false, o).Message);
        Assert.Contains("no respondieron a tiempo", BillingService.Describe(new TaskCanceledException(), false, o).Message);
        Assert.Contains("tiempo máximo (40 min)", BillingService.Describe(new TaskCanceledException(), true, o).Message);
        Assert.Contains("descomprimir", BillingService.Describe(new InvalidDataException(), false, o).Message);
        Assert.Equal("unexpected", BillingService.Describe(new NullReferenceException(), false, o).Kind);
    }
}
