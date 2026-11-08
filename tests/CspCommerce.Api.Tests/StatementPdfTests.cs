using System.Net;
using CspCommerce.Api.Billing;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Tests.Infrastructure;
using UglyToad.PdfPig;

namespace CspCommerce.Api.Tests;

/// <summary>Diagnóstico UX-13: the monthly statement as a server-side PDF, branded, without cost.</summary>
public sealed class StatementPdfTests : IDisposable
{
    // A 1×1 PNG, enough for the logo slot.
    private const string PngBase64 = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==";
    private readonly string _logoPath = Path.Combine(Path.GetTempPath(), $"cspch-logo-{Guid.NewGuid():N}.png");
    private readonly ApiFactory _factory;
    private readonly TestUser _customer = TestUser.Customer();
    private readonly TestUser _otherCustomer = TestUser.Customer();

    public StatementPdfTests()
    {
        File.WriteAllBytes(_logoPath, Convert.FromBase64String(PngBase64));
        _factory = new ApiFactory
        {
            Settings = new()
            {
                ["Branding:Name"] = "Tigo Business Cloud",
                ["Branding:PrimaryColor"] = "#00377b",
                ["Branding:LogoPath"] = _logoPath,
                ["Branding:SupportEmail"] = "soporte@partner.test",
            },
        };
    }

    public void Dispose()
    {
        _factory.Dispose();
        File.Delete(_logoPath);
    }

    private static StatementLine Line(StatementLineCategory category, string description, decimal quantity, decimal revenue, decimal cost,
        string? subscription = null, StatementLineKind kind = StatementLineKind.Charge) => new()
        {
            Kind = kind,
            Category = category,
            Description = description,
            SubscriptionId = subscription,
            Quantity = quantity,
            RevenueUsd = revenue,
            CostUsd = cost,
            PricingBasis = "catalog",
            ChargeStartDate = new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero),
            ChargeEndDate = new DateTimeOffset(2026, 9, 30, 0, 0, 0, TimeSpan.Zero),
        };

    private async Task<(Organization Org, Organization Other, CustomerStatement Statement)> SeedAsync(StatementStatus status = StatementStatus.Approved)
    {
        var org = await _factory.SeedOrganizationAsync("Cliente Andino S.A.", (_customer.ObjectId, OrganizationRole.CustomerAdmin));
        var other = await _factory.SeedOrganizationAsync("Otro Cliente", (_otherCustomer.ObjectId, OrganizationRole.CustomerAdmin));
        var statement = await _factory.WithDbAsync(async db =>
        {
            var invoice = new PartnerInvoice { InvoiceNumber = "G016907411", IngestStatus = InvoiceIngestStatus.Ingested };
            db.PartnerInvoices.Add(invoice);
            var s = new CustomerStatement
            {
                OrganizationId = org.Id,
                PartnerInvoiceId = invoice.Id,
                Number = $"EC-G016907411-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}",
                Currency = "USD",
                Status = status,
                FiscalAuthorizationNumber = status == StatementStatus.Issued ? "FEL-AUTH-123" : null,
            };
            s.Lines.AddRange(
            [
                Line(StatementLineCategory.License, "Microsoft 365 Business Basic · new", 10, 72.00m, 43.21m),
                Line(StatementLineCategory.License, "Microsoft 365 Business Basic · cancelImmediate", -2, -14.40m, -8.64m),
                Line(StatementLineCategory.AzureConsumption, "Azure plan · usage", 1, 110.00m, 98.76m, "sub-azure-0001"),
                Line(StatementLineCategory.Adjustment, "Descuento comercial", 1, -7.60m, 0m, kind: StatementLineKind.Adjustment),
            ]);
            s.RecalculateTotals();
            db.CustomerStatements.Add(s);
            await db.SaveChangesAsync();
            return s;
        });
        return (org, other, statement);
    }

    private static string Text(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        return string.Join(" ", document.GetPages().SelectMany(p => p.GetWords()).Select(w => w.Text));
    }

    [Fact]
    public async Task Member_DownloadsApprovedStatement_AsBrandedPdf_WithoutCost()
    {
        var (org, _, statement) = await SeedAsync();

        var response = await _factory.CreateClientAs(_customer).GetAsync($"/api/v1/organizations/{org.Id}/statements/{statement.Id}/pdf");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/pdf", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal($"estado-de-cuenta-{statement.Number}.pdf", response.Content.Headers.ContentDisposition?.FileNameStar ?? response.Content.Headers.ContentDisposition?.FileName);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.StartsWith("%PDF-", System.Text.Encoding.ASCII.GetString(bytes, 0, 5));

        var text = Text(bytes);
        Assert.Contains("Tigo Business Cloud", text);
        Assert.Contains("soporte@partner.test", text);
        Assert.Contains("Septiembre 2026", text);
        Assert.Contains("Cliente Andino S.A.", text);
        Assert.Contains(statement.Number, text);
        Assert.Contains("Estado de cuenta", text);
        Assert.Contains("ESTADO DE CUENTA MENSUAL", text);
        Assert.DoesNotContain("FACTURA MENSUAL", text);
        Assert.Contains("Licencias", text);
        Assert.Contains("Consumo de Azure", text);
        Assert.Contains("Otros cargos y ajustes", text);
        // Licenses merged by product (10 − 2), Azure by subscription, the adjustment on its own.
        Assert.Contains("Microsoft 365 Business Basic", text);
        Assert.Contains("8 licencias", text);
        Assert.Contains("US$57.60", text);
        Assert.Contains("sub-azure-0001", text);
        Assert.Contains("US$110.00", text);
        Assert.Contains("-US$7.60", text);
        Assert.Contains("US$160.00", text); // total of the month
        Assert.Contains("Este documento no es una factura fiscal", text);
        // Never cost, margin or pricing basis.
        Assert.DoesNotContain("43.21", text);
        Assert.DoesNotContain("8.64", text);
        Assert.DoesNotContain("98.76", text);
        Assert.DoesNotContain("133.33", text); // total cost
        Assert.DoesNotContain("catalog", text);
        Assert.DoesNotContain("Costo", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Margen", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("BORRADOR", text);

        using var document = PdfDocument.Open(bytes);
        Assert.NotEmpty(document.GetPage(1).GetImages()); // logo
        Assert.Equal("Tigo Business Cloud", document.Information.Author);
    }

    [Fact]
    public async Task Pdf_FollowsTheDetailAuthorization()
    {
        var (org, other, statement) = await SeedAsync(StatementStatus.Draft);
        var customer = _factory.CreateClientAs(_customer);
        var url = $"/api/v1/organizations/{org.Id}/statements/{statement.Id}/pdf";

        // Customers never see drafts, exactly like GET /billing/statements/{id}.
        Assert.Equal(HttpStatusCode.NotFound, (await customer.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await customer.GetAsync($"/api/v1/billing/statements/{statement.Id}")).StatusCode);

        // Partner staff may preview the draft; the document says it is one.
        var staff = await _factory.CreateClientAs(TestUser.Finance()).GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, staff.StatusCode);
        var staffText = Text(await staff.Content.ReadAsByteArrayAsync());
        Assert.Contains("BORRADOR", staffText);
        Assert.DoesNotContain("43.21", staffText); // not even for staff: the PDF is the customer document

        await _factory.WithDbAsync(async db =>
        {
            (await db.CustomerStatements.FindAsync(statement.Id))!.Status = StatementStatus.Approved;
            return await db.SaveChangesAsync();
        });
        Assert.Equal(HttpStatusCode.OK, (await customer.GetAsync(url)).StatusCode);

        // Another organization's member: not found, whether through their own organization or the owner's.
        var outsider = _factory.CreateClientAs(_otherCustomer);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.GetAsync($"/api/v1/organizations/{other.Id}/statements/{statement.Id}/pdf")).StatusCode);
        // The statement must belong to the organization in the route, even for staff.
        Assert.Equal(HttpStatusCode.NotFound, (await _factory.CreateClientAs(TestUser.Finance()).GetAsync($"/api/v1/organizations/{other.Id}/statements/{statement.Id}/pdf")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await customer.GetAsync($"/api/v1/organizations/{org.Id}/statements/{Guid.NewGuid()}/pdf")).StatusCode);
        // Anonymous callers are rejected by the fallback policy.
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().GetAsync(url)).StatusCode);
    }

    [Theory]
    [InlineData(StatementStatus.Approved)]
    [InlineData(StatementStatus.Issued)]
    public async Task Pdf_IsAlwaysAStatementOfAccount_NeverATaxInvoice(StatementStatus status)
    {
        // Diagnóstico v2 V2-02 (owner's decision): the PDF is a statement of account, not the legal invoice, also once issued.
        var (org, _, statement) = await SeedAsync(status);

        var bytes = await _factory.CreateClientAs(_customer).GetByteArrayAsync($"/api/v1/organizations/{org.Id}/statements/{statement.Id}/pdf");
        var text = Text(bytes);

        Assert.Contains("Estado de cuenta", text);
        Assert.Contains("Este documento no es una factura fiscal", text);
        Assert.DoesNotContain("Factura emitida", text);
        Assert.DoesNotContain("Documento tributario", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("tributari", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("FEL", text);
        Assert.DoesNotContain("FEL-AUTH-123", text);
        // The document metadata says the same.
        using var pdf = PdfDocument.Open(bytes);
        Assert.StartsWith("Estado de cuenta ", pdf.Information.Title);
    }

    [Fact]
    public void Rows_GroupLikeThePortal_AndKeepOnlyCustomerFields()
    {
        var lines = new[]
        {
            Line(StatementLineCategory.License, "E3 · new", 5, 100m, 80m),
            Line(StatementLineCategory.License, "E3 · renew", 5, 100m, 80m),
            Line(StatementLineCategory.License, "Teams · new", 1, 0m, 0m),
            Line(StatementLineCategory.License, "Teams · cancelImmediate", -1, 0m, 0m),
            Line(StatementLineCategory.AzureConsumption, "Azure plan · usage", 1, 10m, 9m, "sub-a"),
            Line(StatementLineCategory.AzureConsumption, "Azure plan · usage", 1, 20m, 18m, "sub-b"),
        };

        var licenses = StatementPdfModel.Rows(lines, StatementLineCategory.License);
        var azure = StatementPdfModel.Rows(lines, StatementLineCategory.AzureConsumption);

        var e3 = Assert.Single(licenses); // Teams nets to zero and is dropped
        Assert.Equal(("E3", 10m, 200m), (e3.Description, e3.Quantity, e3.Amount));
        Assert.Equal(["sub-b", "sub-a"], azure.Select(r => r.SubscriptionId));
        Assert.DoesNotContain(typeof(StatementPdfRow).GetProperties(), p => p.Name.Contains("Cost", StringComparison.Ordinal) || p.Name.Contains("Margin", StringComparison.Ordinal));
        Assert.DoesNotContain(typeof(StatementPdfModel).GetProperties(), p => p.Name.Contains("Cost", StringComparison.Ordinal) || p.Name.Contains("Margin", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("#0f62fe", true)]
    [InlineData("#ffd200", false)]
    [InlineData("javascript:alert(1)", true)] // invalid falls back to the default brand color
    public void BrandColor_PicksReadableTextLikeThePortal(string hex, bool whiteText)
    {
        var (_, onPrimary) = StatementPdfRenderer.Colors(hex);

        Assert.Equal(whiteText ? (byte)0xff : (byte)0x11, onPrimary.R);
    }

    [Fact]
    public void FileName_KeepsOnlySafeCharacters() =>
        Assert.Equal("estado-de-cuenta-EC-1-2---x.pdf", BillingEndpoints.StatementPdfFileName("EC-1/2\"\r\nx"));
}
