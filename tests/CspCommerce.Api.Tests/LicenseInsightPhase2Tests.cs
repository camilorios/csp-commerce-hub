using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Xml.Linq;
using CspCommerce.Api.Domain;
using CspCommerce.Api.LicenseInsight;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CspCommerce.Api.Tests;

/// <summary>LICENSE-INSIGHT-01 (phase 2): the minimal .xlsx writer.</summary>
public class XlsxWriterTests
{
    internal static Dictionary<string, XDocument> Parts(byte[] xlsx)
    {
        using var zip = new ZipArchive(new MemoryStream(xlsx), ZipArchiveMode.Read);
        return zip.Entries.ToDictionary(e => e.FullName, e =>
        {
            using var stream = e.Open();
            return XDocument.Load(stream);
        });
    }

    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    /// <summary>Every text of a worksheet, row by row (inline strings and numbers).</summary>
    internal static List<List<string>> Cells(Dictionary<string, XDocument> parts, int sheet) =>
        parts[$"xl/worksheets/sheet{sheet}.xml"].Descendants(Main + "row")
            .Select(r => r.Elements(Main + "c").Select(c => (string?)c.Element(Main + "is")?.Element(Main + "t") ?? (string?)c.Element(Main + "v") ?? "").ToList())
            .ToList();

    internal static List<string> SheetNames(Dictionary<string, XDocument> parts) =>
        parts["xl/workbook.xml"].Descendants(Main + "sheet").Select(s => (string)s.Attribute("name")!).ToList();

    [Theory]
    [InlineData(0, "A")]
    [InlineData(25, "Z")]
    [InlineData(26, "AA")]
    [InlineData(37, "AL")]
    [InlineData(701, "ZZ")]
    [InlineData(702, "AAA")]
    public void ColumnName_IsExcelLetters(int index, string expected) => Assert.Equal(expected, XlsxWriter.ColumnName(index));

    [Fact]
    public void Workbook_IsAValidPackage_TextIsNeverAFormula_AndInvalidCharactersAreDropped()
    {
        var sheet = new XlsxSheet("Por: usuario/[1]*?") { FreezeHeader = true, AutoFilter = true };
        sheet.Header("UPN", "Valor").Row("=HYPERLINK(\"http://evil\")", 12.5).Row("a\u0001b\u0008c", XlsxCell.Of((double?)null)).Row(" con espacios ", 3);

        var parts = Parts(XlsxWriter.Write([sheet, new XlsxSheet("Resumen").Row("x")]));

        Assert.Contains("[Content_Types].xml", parts.Keys);
        Assert.Equal(["Por usuario1", "Resumen"], SheetNames(parts));
        var xml = parts["xl/worksheets/sheet1.xml"];
        Assert.Empty(xml.Descendants(Main + "f"));
        var cells = xml.Descendants(Main + "c").ToList();
        Assert.Equal("inlineStr", (string?)cells.Single(c => (string?)c.Attribute("r") == "A2").Attribute("t"));
        Assert.Null(cells.Single(c => (string?)c.Attribute("r") == "B2").Attribute("t"));
        Assert.Equal([["UPN", "Valor"], ["=HYPERLINK(\"http://evil\")", "12.5"], ["abc"], [" con espacios ", "3"]], Cells(parts, 1));
        Assert.Equal("A1:B4", (string?)xml.Descendants(Main + "autoFilter").Single().Attribute("ref"));
        Assert.Equal("frozen", (string?)xml.Descendants(Main + "pane").Single().Attribute("state"));
        Assert.Equal("1", (string?)cells.Single(c => (string?)c.Attribute("r") == "A1").Attribute("s"));
    }

    [Fact]
    public void SheetNames_MustBeUnique_AndAtMost31Characters()
    {
        Assert.Equal(XlsxSheet.MaxNameLength, new XlsxSheet(new string('x', 40)).Name.Length);
        Assert.Throws<ArgumentException>(() => XlsxWriter.Write([new XlsxSheet("A"), new XlsxSheet("a")]));
    }
}

/// <summary>
/// LICENSE-INSIGHT-01 (phase 2): per-user detail (paged, filters), Excel export, the customer's read-only endpoints for its
/// Global Administrator, isolation (query filters and Row-Level Security) and the feature flag.
/// </summary>
public sealed class LicenseInsightPhase2Tests : IDisposable
{
    private static readonly JsonSerializerOptions Json = HttpClientJson.Options;

    private readonly ApiFactory _factory = new()
    {
        Settings = new() { ["LicenseInsight:Enabled"] = "true", ["LicenseInsight:Schedule:Enabled"] = "false" },
    };

    public void Dispose() => _factory.Dispose();

    private async Task<LicenseInsightOverviewDto> RunToEndAsync(Guid id)
    {
        var op = _factory.CreateClientAs(TestUser.Operator());
        Assert.Equal(HttpStatusCode.Accepted, (await op.PostAsync($"/api/v1/organizations/{id}/license-insight/runs", null)).StatusCode);
        for (var i = 0; i < 200; i++)
        {
            var overview = await op.GetFromJsonAsync<LicenseInsightOverviewDto>($"/api/v1/organizations/{id}/license-insight", Json);
            if (overview!.LatestRun is { Status: not (LicenseInsightRunStatus.Pending or LicenseInsightRunStatus.Running) })
            {
                return overview;
            }
            await Task.Delay(50);
        }
        throw new TimeoutException("The license insight run did not finish.");
    }

    private static Task<LicenseInsightUserPageDto?> PageAsync(HttpClient client, string url) => client.GetFromJsonAsync<LicenseInsightUserPageDto>(url, Json);

    [Fact]
    public async Task Users_PagedLowestAdoptionFirst_FilteredBySegmentLicenseAndSearch()
    {
        var org = await LicenseInsightApiTests.SeedAsync(_factory, "Contoso");
        var run = (await RunToEndAsync(org.Id)).LatestRun!;
        var finance = _factory.CreateClientAs(TestUser.Finance());
        var url = $"/api/v1/organizations/{org.Id}/license-insight/users";

        var first = await PageAsync(finance, url + "?pageSize=4");
        var second = await PageAsync(finance, url + "?pageSize=4&page=2");
        Assert.Equal((6, 4, 2, run.Id, run.ReportRefreshDate, false), (first!.TotalCount, first.Items.Count, second!.Items.Count, first.RunId, first.ReportRefreshDate, first.NamesConcealed));
        var all = first.Items.Concat(second.Items).ToList();
        Assert.Equal(6, all.Select(u => u.UserPrincipalName).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(all.Select(u => u.AdoptionPercent).Order(), all.Select(u => u.AdoptionPercent));

        var inactive = await PageAsync(finance, url + "?segment=Inactive");
        Assert.All(inactive!.Items, u => Assert.Equal(LicenseInsightSegment.Inactive, u.Segment));
        Assert.Equal(1, inactive.TotalCount);

        // Whole part number, case-insensitive: SPB holders (ana, Beto, dario; eva's account is disabled and not analyzed).
        var spb = await PageAsync(finance, url + "?sku=spb");
        Assert.Equal(["ana@contoso.com", "beto@contoso.com", "dario@contoso.com"], spb!.Items.Select(u => u.UserPrincipalName.ToLowerInvariant()).Order());
        Assert.All(spb.Items, u => Assert.Contains(u.Licenses, l => l.SkuPartNumber == "SPB"));
        Assert.Equal(0, (await PageAsync(finance, url + "?sku=SP"))!.TotalCount);

        var search = await PageAsync(finance, url + "?search=" + Uri.EscapeDataString("pérez"));
        Assert.Equal("ana@contoso.com", Assert.Single(search!.Items).UserPrincipalName);
        var combined = await PageAsync(finance, url + "?search=DARIO&sku=SPB");
        Assert.Equal("dario@contoso.com", Assert.Single(combined!.Items).UserPrincipalName);
        Assert.Equal(LicenseInsightReport.MaxPageSize, (await PageAsync(finance, url + "?pageSize=5000"))!.PageSize);
        Assert.Equal(1, (await PageAsync(finance, url + "?page=-3"))!.Page);
    }

    [Fact]
    public async Task Export_WorkbookWithSummaryPerUserAndPerLicense_ForEveryPartnerRole()
    {
        var org = await LicenseInsightApiTests.SeedAsync(_factory, "Contoso");
        await RunToEndAsync(org.Id);

        var response = await _factory.CreateClientAs(TestUser.Finance()).GetAsync($"/api/v1/organizations/{org.Id}/license-insight/export");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(XlsxWriter.ContentType, response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("uso-de-licencias-2026-11-28.xlsx", response.Content.Headers.ContentDisposition?.FileNameStar ?? response.Content.Headers.ContentDisposition?.FileName);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
        var parts = XlsxWriterTests.Parts(await response.Content.ReadAsByteArrayAsync());
        Assert.Equal(["Resumen", "Por usuario", "Por licencia"], XlsxWriterTests.SheetNames(parts));
        var summary = XlsxWriterTests.Cells(parts, 1);
        Assert.Contains(summary, r => r.SequenceEqual(["Cliente", "Contoso"]));
        Assert.Contains(summary, r => r.SequenceEqual(["Fecha de corte del reporte", "2026-11-28"]));
        Assert.Contains(summary, r => r.Count > 0 && r[0] == "Teams" && r[^1] == "66.7");
        Assert.Contains(summary, r => r.SequenceEqual(["Microsoft 365 Copilot", "Sin datos de uso"]));
        var users = XlsxWriterTests.Cells(parts, 2);
        Assert.Equal("UPN", users[0][0]);
        Assert.Equal(7, users.Count);
        var licenses = XlsxWriterTests.Cells(parts, 3);
        Assert.Equal(["SPB", "FLOW_FREE", "O365_BUSINESS_ESSENTIALS"], licenses.Skip(1).Select(r => r[1]));
    }

    [Fact]
    public async Task Export_WithoutASuccessfulRun_IsConflictNoReport()
    {
        var org = await LicenseInsightApiTests.SeedAsync(_factory, "Sin lectura");

        var response = await _factory.CreateClientAs(TestUser.Admin()).GetAsync($"/api/v1/organizations/{org.Id}/license-insight/export");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(LicenseInsightEndpoints.CodeNoReport, (await response.Content.ReadFromJsonAsync<ProblemDetails>(Json))!.Extensions["code"]?.ToString());
        var page = await PageAsync(_factory.CreateClientAs(TestUser.Admin()), $"/api/v1/organizations/{org.Id}/license-insight/users");
        Assert.Equal((0, (Guid?)null), (page!.TotalCount, page.RunId));
    }

    [Fact]
    public async Task ConcealedNames_EmptyDetail_AndTheWorkbookExplainsIt()
    {
        foreach (var report in LicenseUsageClient.Reports)
        {
            _factory.LicenseGraph.Csv[report] = FakeLicenseGraph.Concealed(report);
        }
        var org = await LicenseInsightApiTests.SeedAsync(_factory, "Fabrikam");
        await RunToEndAsync(org.Id);
        var admin = _factory.CreateClientAs(TestUser.Admin());

        var page = await PageAsync(admin, $"/api/v1/organizations/{org.Id}/license-insight/users");
        var parts = XlsxWriterTests.Parts(await admin.GetByteArrayAsync($"/api/v1/organizations/{org.Id}/license-insight/export"));

        Assert.Equal((0, true), (page!.TotalCount, page.NamesConcealed));
        var users = XlsxWriterTests.Cells(parts, 2);
        Assert.Equal("Sin detalle por usuario", users[0][0]);
        Assert.Contains("Informes", users[1][0]);
        Assert.Equal(4, XlsxWriterTests.Cells(parts, 3).Count);
    }

    [Fact]
    public async Task Customer_GlobalAdmin_ReadsAndExportsOwnOrganization_WithoutPartnerDetails()
    {
        var tenant = Guid.NewGuid();
        var org = await LicenseInsightApiTests.SeedAsync(_factory, "Contoso", tenant);
        var run = (await RunToEndAsync(org.Id)).LatestRun!;
        await _factory.WithDbAsync(async db =>
        {
            var stored = await db.LicenseInsightRuns.SingleAsync(r => r.Id == run.Id);
            stored.Error = "detalle técnico del partner";
            return await db.SaveChangesAsync();
        });
        var customer = _factory.CreateClientAs(TestUser.FromCustomerTenant(tenant));
        var url = $"/api/v1/organizations/{org.Id}/license-usage";

        var overview = await customer.GetFromJsonAsync<LicenseInsightOverviewDto>(url, Json);
        Assert.Equal((run.Id, LicenseInsightRunStatus.Succeeded), (overview!.LatestRun!.Id, overview.LatestRun.Status));
        Assert.Null(overview.LatestRun.RequestedBy);
        Assert.Null(overview.LatestRun.Error);
        Assert.Null(overview.Report!.Run.RequestedBy);
        Assert.Equal(3, overview.Report.Licenses.Count);
        Assert.Equal(6, (await PageAsync(customer, url + "/users"))!.TotalCount);
        var export = await customer.GetAsync(url + "/export");
        Assert.Equal((HttpStatusCode.OK, XlsxWriter.ContentType), (export.StatusCode, export.Content.Headers.ContentType?.MediaType));

        // Read and export only: no relaunch from the portal (no route, and the partner's route stays partner-only).
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await customer.PostAsync(url, null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.PostAsync($"/api/v1/organizations/{org.Id}/license-insight/runs", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync($"/api/v1/organizations/{org.Id}/license-insight/users")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync($"/api/v1/organizations/{org.Id}/license-insight/export")).StatusCode);
    }

    [Fact]
    public async Task Customer_Endpoints_OnlyForTheGlobalAdministratorOfTheCustomerTenant()
    {
        var tenant = Guid.NewGuid();
        var org = await LicenseInsightApiTests.SeedAsync(_factory, "Permisos", tenant);
        var url = $"/api/v1/organizations/{org.Id}/license-usage";

        foreach (var path in new[] { "", "/users", "/export" })
        {
            // Partner staff use the console endpoints; the customer ones are for the customer's Global Administrator only.
            Assert.Equal(HttpStatusCode.Forbidden, (await _factory.CreateClientAs(TestUser.Admin()).GetAsync(url + path)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await _factory.CreateClientAs(TestUser.NonAdminFromCustomerTenant(tenant)).GetAsync(url + path)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().GetAsync(url + path)).StatusCode);
        }
        // No successful run yet: the overview is empty and the export says so.
        var customer = _factory.CreateClientAs(TestUser.FromCustomerTenant(tenant));
        var overview = await customer.GetFromJsonAsync<LicenseInsightOverviewDto>(url, Json);
        Assert.Equal((org.Id, (LicenseInsightRunDto?)null, (LicenseInsightReportDto?)null), (overview!.OrganizationId, overview.LatestRun, overview.Report));
        Assert.Equal(HttpStatusCode.Conflict, (await customer.GetAsync(url + "/export")).StatusCode);
    }

    [Fact]
    public async Task Customer_NeverReadsAnotherOrganization_QueryFiltersAndRowLevelSecurity()
    {
        var tenantA = Guid.NewGuid();
        var orgA = await LicenseInsightApiTests.SeedAsync(_factory, "Cliente A", tenantA);
        var orgB = await LicenseInsightApiTests.SeedAsync(_factory, "Cliente B");
        await RunToEndAsync(orgB.Id);
        var customerA = TestUser.FromCustomerTenant(tenantA);
        var client = _factory.CreateClientAs(customerA);

        foreach (var path in new[] { "", "/users", "/export" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/organizations/{orgB.Id}/license-usage{path}")).StatusCode);
        }
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/v1/organizations/{orgA.Id}/license-usage")).StatusCode);

        // The report reads themselves, with customer A's context, on B's organization: nothing (filters; and RLS in PostgreSQL).
        var callerA = new CustomerCaller(customerA.ObjectId, tenantA);
        using var scope = _factory.Services.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<AppDbContext>>();
        await using (var db = new AppDbContext(options, callerA, TimeProvider.System))
        {
            Assert.Null(await LicenseInsightReport.LatestSucceededAsync(db, orgB.Id, default));
            Assert.Equal(0, (await LicenseInsightReport.UsersAsync(db, orgB.Id, new LicenseInsightUserFilter(null, null, null), 1, 25, default)).TotalCount);
        }
        if (ApiFactory.UsesPostgres)
        {
            // Without the EF filters, Row-Level Security alone still hides B's runs, users and licenses from A.
            await using var db = new AppDbContext(
                new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(_factory.ApplicationConnectionString).Options, callerA, TimeProvider.System);
            Assert.Equal(0, await db.LicenseInsightRuns.IgnoreQueryFilters().CountAsync(r => r.OrganizationId == orgB.Id));
            Assert.Equal(0, await db.LicenseInsightUsers.IgnoreQueryFilters().CountAsync(u => u.OrganizationId == orgB.Id));
            Assert.Equal(0, await db.LicenseInsightLicenses.IgnoreQueryFilters().CountAsync(l => l.OrganizationId == orgB.Id));
        }
    }

    [Fact]
    public async Task Me_SaysTheFeatureIsOn()
    {
        var me = await _factory.CreateClientAs(TestUser.Finance()).GetFromJsonAsync<MeDto>("/api/v1/me", Json);
        Assert.True(me!.Features!.LicenseInsight);
    }

    private sealed record CustomerCaller(Guid? ObjectId, Guid? TenantId) : ICurrentUser
    {
        public bool IsPartnerStaff => false;
        public bool IsHomeTenant => false;
        public string? CorrelationId => null;
    }
}

/// <summary>LICENSE-INSIGHT-01 (phase 2): with the flag off (the default) the new endpoints answer 404 too.</summary>
public sealed class LicenseInsightPhase2DisabledTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public LicenseInsightPhase2DisabledTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public async Task FlagOff_PartnerAndCustomerEndpointsAnswer404()
    {
        var tenant = Guid.NewGuid();
        var org = await LicenseInsightApiTests.SeedAsync(_factory, "Apagado F2", tenant);
        var admin = _factory.CreateClientAs(TestUser.Admin());
        var customer = _factory.CreateClientAs(TestUser.FromCustomerTenant(tenant));

        foreach (var path in new[] { "/license-insight/users", "/license-insight/export" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/v1/organizations/{org.Id}{path}")).StatusCode);
        }
        foreach (var path in new[] { "/license-usage", "/license-usage/users", "/license-usage/export" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await customer.GetAsync($"/api/v1/organizations/{org.Id}{path}")).StatusCode);
        }
        Assert.False((await customer.GetFromJsonAsync<MeDto>("/api/v1/me", HttpClientJson.Options))!.Features!.LicenseInsight);
    }
}
