using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using CspCommerce.Api.Billing;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CspCommerce.Api.Tests;

/// <summary>
/// Fixtures with the official columns of the new commerce billed invoice reconciliation
/// (learn.microsoft.com/partner-center/billing/modern-invoice-reconciliation-file), in their documented order:
/// as Partner Center downloads it (UTF-8 with BOM, apostrophe-guarded numbers, 0E-20, JSON in ReferenceId) and as
/// Excel re-saves it in Spanish (semicolons, decimal comma, d/M/yyyy, Windows-1252).
/// </summary>
internal static class BillingFixtures
{
    public const string Invoice = "G016907411";
    public static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid TenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");
    public static readonly Guid TenantUnsynced = Guid.Parse("33333333-3333-3333-3333-333333333333");

    public static string PathOf(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Billing", name);

    public const string Official = "nce-billed-invoice-recon-G016907411.csv";
    public const string ExcelSpanish = "nce-billed-invoice-recon-G016907411-excel-es.csv";
    public const string DailyRatedUsage = "nce-billed-daily-rated-usage-G016907411.csv";

    public static string Zip(string name)
    {
        var path = Path.Combine(Path.GetTempPath(), $"recon-{Guid.NewGuid():N}.zip");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        zip.CreateEntryFromFile(PathOf(name), name);
        return path;
    }
}

public class ReconciliationFileTests
{
    private static async Task<List<ReconciliationRecord>> ReadAsync(string path) =>
        await ReconciliationFile.ReadAsync(path, CancellationToken.None).ToListAsync();

    [Fact]
    public async Task OfficialPartnerCenterCsv_IsRead_WithBomApostrophesExponentsAndJsonCells()
    {
        var path = BillingFixtures.PathOf(BillingFixtures.Official);
        var info = await ReconciliationFile.InspectAsync(path, CancellationToken.None);
        var records = await ReadAsync(path);

        Assert.Equal(ReconciliationFileKind.InvoiceReconciliation, info.Kind);
        Assert.Equal(48, info.Columns.Count);
        Assert.Equal("PartnerId", info.Columns[0]); // the BOM is not part of the first column name
        Assert.Empty(info.MissingColumns);
        Assert.Equal(BillingFixtures.Invoice, info.FirstInvoiceNumber);
        Assert.Null(ReconciliationFile.Problem(info));

        Assert.Equal(4, records.Count);
        var first = records[0];
        Assert.Equal("Cliente A, S.A.", first.CustomerName); // quoted comma
        Assert.Equal(60m, first.Subtotal);                  // '60.00000000000000000000
        Assert.Equal(0m, first.TaxTotal);                   // '0E-20
        Assert.Equal(6m, first.EffectiveUnitPrice);         // 33 decimals
        Assert.Equal(new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero), first.ChargeStartDate);
        Assert.StartsWith("{\"osId\"", first.ReferenceId);  // JSON ReferenceId since 2026-06-15
        Assert.Equal(-12m, records[1].Subtotal);
        Assert.Equal("Data Stored (GB/Month), \"Hot\" tier", records[2].TermAndBillingCycle);
        Assert.Equal(1219.512195121951219512m, records[2].BillableQuantity);
        Assert.Equal(178m, records.Sum(r => r.Total ?? 0));
    }

    [Fact]
    public async Task ExcelSpanishResave_IsRead_WithSemicolonsDecimalCommaDayFirstDatesAndWindows1252()
    {
        var path = BillingFixtures.PathOf(BillingFixtures.ExcelSpanish);
        var info = await ReconciliationFile.InspectAsync(path, CancellationToken.None);
        var records = await ReadAsync(path);

        Assert.Equal(";", info.Delimiter);
        Assert.Equal("Windows-1252", info.Encoding, ignoreCase: true);
        Assert.Equal(4, records.Count);
        Assert.Equal("Compañía B — Guatemala", records[2].CustomerName);
        Assert.Equal(0.082m, records[2].EffectiveUnitPrice);
        Assert.Equal(new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero), records[0].ChargeStartDate);
        Assert.Equal(new DateTimeOffset(2026, 9, 30, 0, 0, 0, TimeSpan.Zero), records[0].ChargeEndDate); // 30/9/2026
        Assert.Equal(178m, records.Sum(r => r.Total ?? 0));
    }

    [Fact]
    public async Task ZippedCsv_IsUnwrapped()
    {
        var zip = BillingFixtures.Zip(BillingFixtures.Official);
        try
        {
            Assert.Equal(4, (await ReadAsync(zip)).Count);
            Assert.Equal("csv.zip", (await ReconciliationFile.InspectAsync(zip, CancellationToken.None)).Format);
        }
        finally
        {
            File.Delete(zip);
        }
    }

    [Fact]
    public async Task DailyRatedUsage_IsRecognized_AndRefusedWithTheRightFileToDownload()
    {
        var info = await ReconciliationFile.InspectAsync(BillingFixtures.PathOf(BillingFixtures.DailyRatedUsage), CancellationToken.None);

        Assert.Equal(ReconciliationFileKind.DailyRatedUsage, info.Kind);
        Assert.Contains("uso diario", ReconciliationFile.Problem(info));
        Assert.Contains("Archivo de conciliación", ReconciliationFile.Problem(info));
    }

    [Theory]
    [InlineData("Customer Id", "CustomerId")]
    [InlineData("customer_id", "CustomerId")]
    [InlineData("customerId", "CustomerId")]
    [InlineData("\uFEFFPartnerId", "partnerid")]
    [InlineData("Effective Unit Price", "EffectiveUnitPrice")]
    [InlineData("Invoice Id", "InvoiceNumber")]
    public void Headers_AreMatchedIgnoringCaseSpacesAndUnderscores(string header, string expected) =>
        Assert.Equal(expected, ReconciliationFile.NormalizeHeader(header));

    [Theory]
    [InlineData("'0E-20", false, "0")]
    [InlineData("'0.097000000000000000000000000000000", false, "0.097")]
    [InlineData("-12.00000000000000000000", false, "-12")]
    [InlineData("60,5", true, "60.5")]
    [InlineData("1.234,56", true, "1234.56")]
    [InlineData("1,234.56", false, "1234.56")]
    [InlineData("(5.00)", false, "-5")]
    public void Decimals_AcceptMicrosoftAndExcelFormats(string text, bool commaDecimals, string expected) =>
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), ReconciliationFile.ParseDecimal(text, commaDecimals));

    [Theory]
    [InlineData("2026-09-01T00:00:00Z", false)]
    [InlineData("2026-09-01T00:00:00", false)]
    [InlineData("2026-09-01", false)]
    [InlineData("9/1/2026 12:00:00 AM", false)]
    [InlineData("1/9/2026 0:00", true)]
    public void Dates_AreUtc_AndFollowTheFileLocale(string text, bool dayFirst) =>
        Assert.Equal(new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero), ReconciliationFile.ParseDate(text, dayFirst));

    [Fact]
    public async Task InvalidNumber_ReportsRowAndColumn()
    {
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, "CustomerId,InvoiceNumber,ProductId,Subtotal,Currency\r\n11111111-1111-1111-1111-111111111111,G1234,P,abc,USD\r\n");
            var ex = await Assert.ThrowsAsync<ReconciliationFileException>(() => ReadAsync(path));
            Assert.Contains("Fila 2, columna Subtotal", ex.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }
}

/// <summary>Upload of the reconciliation file in the console, end to end, without any Microsoft Graph permission.</summary>
public sealed class ReconciliationUploadFlowTests : IDisposable
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;

    // Billing:Enabled=false is the deployed default: the manual path must not depend on the Graph permission.
    private readonly ApiFactory _factory = new() { Settings = new() { ["Billing:Enabled"] = "false" } };
    private readonly TestUser _finance = TestUser.Finance();
    private readonly TestUser _customerA = TestUser.Customer();

    public void Dispose() => _factory.Dispose();

    private async Task SeedAsync()
    {
        var orgA = await _factory.SeedOrganizationAsync("Cliente A", (_customerA.ObjectId, OrganizationRole.CustomerAdmin));
        var orgB = await _factory.SeedOrganizationAsync("Cliente B");
        await _factory.WithDbAsync(async db =>
        {
            (await db.Organizations.FindAsync(orgA.Id))!.PartnerCenterTenantId = BillingFixtures.TenantA;
            (await db.Organizations.FindAsync(orgB.Id))!.PartnerCenterTenantId = BillingFixtures.TenantB;
            db.CatalogItems.Add(new CatalogItem
            {
                Sku = "BB-Y",
                Name = "Business Basic",
                Category = new ProductCategory { Name = "M365", Slug = "m365" },
                CostUsd = 6m,
                DefaultMarginPercent = 20m,
                PartnerCenterProductId = "CFQ7TTC0LH18",
                PartnerCenterSkuId = "0001",
            });
            return await db.SaveChangesAsync();
        });
    }

    private static MultipartFormDataContent Form(string path, string fileName, string? invoiceNumber = null)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(File.ReadAllBytes(path));
        file.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        form.Add(file, "file", fileName);
        if (invoiceNumber is not null)
        {
            form.Add(new StringContent(invoiceNumber), "invoiceNumber");
        }
        return form;
    }

    private async Task<PartnerInvoiceDto> WaitAsync(HttpClient client, Guid id)
    {
        for (var i = 0; i < 300; i++)
        {
            var list = await client.GetFromJsonAsync<List<PartnerInvoiceDto>>("/api/v1/billing/invoices", Json);
            var current = list!.Single(x => x.Id == id);
            if (current.IngestStatus is InvoiceIngestStatus.Ingested or InvoiceIngestStatus.Failed)
            {
                return current;
            }
            await Task.Delay(50);
        }
        throw new TimeoutException("Ingestion did not finish.");
    }

    [Theory]
    [InlineData(BillingFixtures.Official)]
    [InlineData(BillingFixtures.ExcelSpanish)]
    public async Task Upload_RegistersTheInvoiceFromTheFile_IngestsIt_AndStatementsReachSelfService(string fixture)
    {
        await SeedAsync();
        var finance = _factory.CreateClientAs(_finance);

        var response = await finance.PostAsync("/api/v1/billing/invoices/upload", Form(BillingFixtures.PathOf(fixture), fixture));
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var accepted = (await response.Content.ReadFromJsonAsync<PartnerInvoiceDto>(Json))!;
        Assert.Equal(BillingFixtures.Invoice, accepted.InvoiceNumber);
        Assert.Equal(InvoiceSource.Upload, accepted.Source);

        var invoice = await WaitAsync(finance, accepted.Id);
        Assert.True(invoice.IngestStatus == InvoiceIngestStatus.Ingested, invoice.Error);
        Assert.Equal(4, invoice.LineCount);
        Assert.Equal(178m, invoice.TotalCharges);
        Assert.Equal(fixture, invoice.SourceFileName);
        Assert.Equal(new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero), invoice.BillingPeriodStart);

        // Same flow as a Graph ingestion from here: drafts → approve → the customer sees it in self-service.
        var generated = await finance.PostAsync($"/api/v1/billing/invoices/{invoice.Id}/statements", null);
        Assert.Equal(HttpStatusCode.OK, generated.StatusCode);
        var rows = await finance.GetFromJsonAsync<List<ProfitabilityRow>>($"/api/v1/billing/invoices/{invoice.Id}/profitability", Json);
        Assert.Equal(2, rows!.Count);
        var rowA = rows.Single(r => r.OrganizationName == "Cliente A");
        var statement = await finance.GetFromJsonAsync<StatementDto>($"/api/v1/billing/statements/{rowA.StatementId}", Json);
        Assert.Equal(HttpStatusCode.OK, (await finance.PostAsJsonAsync($"/api/v1/billing/statements/{statement!.Id}/approve",
            new StatementActionRequest(statement.ConcurrencyStamp), Json)).StatusCode);

        var customer = _factory.CreateClientAs(_customerA);
        var mine = await customer.GetFromJsonAsync<List<StatementDto>>($"/api/v1/organizations/{rowA.OrganizationId}/statements", Json);
        var shown = Assert.Single(mine!);
        Assert.Equal(57.60m, shown.Revenue); // (60 − 12) × 7.20 / 6
        Assert.Null(shown.Cost);
        Assert.Equal(HttpStatusCode.OK, (await customer.GetAsync($"/api/v1/organizations/{rowA.OrganizationId}/statements/{shown.Id}/pdf")).StatusCode);
    }

    [Fact]
    public async Task Upload_OfAZip_Works()
    {
        await SeedAsync();
        var zip = BillingFixtures.Zip(BillingFixtures.Official);
        try
        {
            var finance = _factory.CreateClientAs(_finance);
            var response = await finance.PostAsync("/api/v1/billing/invoices/upload", Form(zip, "G016907411.zip", "g016907411"));
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            var invoice = await WaitAsync(finance, (await response.Content.ReadFromJsonAsync<PartnerInvoiceDto>(Json))!.Id);
            Assert.Equal(InvoiceIngestStatus.Ingested, invoice.IngestStatus);
        }
        finally
        {
            File.Delete(zip);
        }
    }

    [Fact]
    public async Task Upload_RefusesTheWrongFile_WithAReasonFinanceCanAct_On()
    {
        var finance = _factory.CreateClientAs(_finance);

        var usage = await finance.PostAsync("/api/v1/billing/invoices/upload", Form(BillingFixtures.PathOf(BillingFixtures.DailyRatedUsage), "usage.csv"));
        Assert.Equal(HttpStatusCode.BadRequest, usage.StatusCode);
        Assert.Contains("uso diario", await usage.Content.ReadAsStringAsync());

        var mismatch = await finance.PostAsync("/api/v1/billing/invoices/upload", Form(BillingFixtures.PathOf(BillingFixtures.Official), "x.csv", "G999999999"));
        Assert.Equal(HttpStatusCode.BadRequest, mismatch.StatusCode);
        Assert.Contains("G016907411", await mismatch.Content.ReadAsStringAsync());

        // A refused file registers nothing.
        Assert.Empty(await _factory.WithDbAsync(db => db.PartnerInvoices.ToListAsync()));
    }

    [Fact]
    public async Task Upload_IsForFinanceOnly()
    {
        var customer = _factory.CreateClientAs(_customerA);
        var response = await customer.PostAsync("/api/v1/billing/invoices/upload", Form(BillingFixtures.PathOf(BillingFixtures.Official), "x.csv"));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public void Upload_RaisesBothTheRequestAndTheMultipartFormLimits()
    {
        // Kestrel's 30 MB body limit and the 128 MB multipart limit would both reject a real month of a large partner.
        using var scope = _factory.Services.CreateScope();
        var endpoint = scope.ServiceProvider.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Single(e => e.RoutePattern.RawText == "/api/v1/billing/invoices/upload");

        Assert.Equal(ReconciliationFile.MaxUploadBytes, endpoint.Metadata.GetMetadata<IRequestSizeLimitMetadata>()!.MaxRequestBodySize);
        Assert.Equal(ReconciliationFile.MaxUploadBytes, endpoint.Metadata.GetMetadata<IFormOptionsMetadata>()!.MultipartBodyLengthLimit);
    }
}

/// <summary>
/// Regression: since 2026-06-15 Microsoft writes ReferenceId as a JSON object. The Graph ingestion deserialized it into
/// a string, threw a JsonException that the ingestion did not catch, and the invoice stayed "Ingesting" (button
/// disabled, 409 on retry) until the API restarted.
/// </summary>
public sealed class GraphReconciliationFormatTests : IDisposable
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;
    private readonly ApiFactory _factory = new();
    private readonly TestUser _finance = TestUser.Finance();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task GraphIngestion_AcceptsJsonReferenceId_AndTextNumbers()
    {
        _factory.PartnerCenter.ReconciliationRecords.Add(new Dictionary<string, object?>
        {
            ["PartnerId"] = "aaaabbbb-0000-cccc-1111-dddd2222eeee",
            ["CustomerId"] = BillingFixtures.TenantA.ToString(),
            ["CustomerName"] = "Cliente A",
            ["InvoiceNumber"] = BillingFixtures.Invoice,
            ["ProductId"] = "CFQ7TTC0LH18",
            ["SkuId"] = "0001",
            ["ChargeType"] = "new",
            ["UnitPrice"] = "'6.000000000000000000000000000000000",
            ["EffectiveUnitPrice"] = 6.000000000000000000000000000000000m,
            ["BillableQuantity"] = "10.000000000000000000",
            ["Subtotal"] = "60.00000000000000000000",
            ["TaxTotal"] = "0E-20",
            ["Total"] = 60m,
            ["Currency"] = "USD",
            ["ChargeStartDate"] = "2026-09-01T00:00:00Z",
            ["ChargeEndDate"] = "2026-09-30T00:00:00Z",
            ["ReferenceId"] = new { osId = "ab12Cdef-GiJ3-ab12-Cdef-ab12CdefGiJ3", id = "ab12CdefGiJ3", v = 2 },
            ["PriceAdjustmentDescription"] = new[] { "15.0% Partner earned credit for services managed" },
            ["ProductQualifiers"] = new[] { "Add-on" },
        });
        var finance = _factory.CreateClientAs(_finance);
        var created = await finance.PostAsJsonAsync("/api/v1/billing/invoices", new RegisterInvoiceRequest(BillingFixtures.Invoice), Json);
        var invoice = (await created.Content.ReadFromJsonAsync<PartnerInvoiceDto>(Json))!;

        Assert.Equal(HttpStatusCode.Accepted, (await finance.PostAsync($"/api/v1/billing/invoices/{invoice.Id}/ingest", null)).StatusCode);
        PartnerInvoiceDto? current = null;
        for (var i = 0; i < 200 && current?.IngestStatus is null or InvoiceIngestStatus.Ingesting; i++)
        {
            await Task.Delay(50);
            current = (await finance.GetFromJsonAsync<List<PartnerInvoiceDto>>("/api/v1/billing/invoices", Json))!.Single(x => x.Id == invoice.Id);
        }

        Assert.True(current!.IngestStatus == InvoiceIngestStatus.Ingested, $"{current.IngestStatus}: {current.Error}");
        Assert.Equal(60m, current.TotalCharges);
        var line = await _factory.WithDbAsync(db => db.ReconciliationLines.SingleAsync());
        Assert.StartsWith("{\"osId\"", line.ReferenceId);
    }

    [Fact]
    public async Task GraphIngestion_ThatFailsUnexpectedly_EndsFailed_NeverStuckIngesting()
    {
        _factory.PartnerCenter.ReconciliationRecords.Add(new { CustomerId = "not-a-guid", InvoiceNumber = BillingFixtures.Invoice, Subtotal = 1m, Currency = "USD" });
        var finance = _factory.CreateClientAs(_finance);
        var created = await finance.PostAsJsonAsync("/api/v1/billing/invoices", new RegisterInvoiceRequest(BillingFixtures.Invoice), Json);
        var invoice = (await created.Content.ReadFromJsonAsync<PartnerInvoiceDto>(Json))!;

        await finance.PostAsync($"/api/v1/billing/invoices/{invoice.Id}/ingest", null);
        PartnerInvoiceDto? current = null;
        for (var i = 0; i < 200 && current?.IngestStatus is null or InvoiceIngestStatus.Ingesting; i++)
        {
            await Task.Delay(50);
            current = (await finance.GetFromJsonAsync<List<PartnerInvoiceDto>>("/api/v1/billing/invoices", Json))!.Single(x => x.Id == invoice.Id);
        }

        Assert.Equal(InvoiceIngestStatus.Failed, current!.IngestStatus);
        Assert.Contains("CustomerId", current.Error);
    }
}
