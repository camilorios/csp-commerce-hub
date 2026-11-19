using System.Net;
using System.Net.Http.Json;
using System.Text;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Marketplace;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Support;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CspCommerce.Api.Tests;

/// <summary>ADMIN-SUP-01: follow-up board of the partner console (portal-soporte «Admin.cs»).</summary>
public sealed class SupportDashboardTests : IDisposable
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;
    private readonly ApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    private async Task<Organization> OrgAsync(string name, Guid? tenant = null) => await _factory.WithDbAsync(async db =>
    {
        var org = new Organization { Name = name, CountryCode = "CO", PartnerCenterTenantId = tenant ?? Guid.NewGuid() };
        db.Organizations.Add(org);
        await db.SaveChangesAsync();
        return org;
    });

    private Task<int> CaseAsync(Guid orgId, SupportSeverity severity, SupportCaseStatus status, int ageDays, string subject = "Caso") => _factory.WithDbAsync(async db =>
    {
        var conversation = new SupportConversation { OrganizationId = orgId, UserObjectId = Guid.NewGuid() };
        db.SupportConversations.Add(conversation);
        var c = new SupportCase
        {
            OrganizationId = orgId,
            ConversationId = conversation.Id,
            Number = $"SUP-{Guid.NewGuid():N}"[..16],
            Subject = subject,
            Severity = severity,
            Status = status,
        };
        db.SupportCases.Add(c);
        await db.SaveChangesAsync();
        // CreatedAt is stamped on insert; backdate it for the age buckets.
        c.CreatedAt = DateTimeOffset.UtcNow.AddDays(-ageDays).AddMinutes(-5);
        return await db.SaveChangesAsync();
    });

    /// <summary>A managed plan delivered live (as ManagedServicePlansApiTests.DeliverAsync).</summary>
    private Task DeliverPlanAsync(Guid orgId) => _factory.WithDbAsync(async db =>
    {
        var category = new ProductCategory { Name = "Servicios administrados", Slug = $"sa-{Guid.NewGuid():N}" };
        var template = ManagedServicePlans.Templates.First(t => t.Name == "Enterprise" && t.ServiceLine == ManagedServiceLine.Microsoft365);
        var item = new CatalogItem
        {
            Sku = $"{template.Sku}-{Guid.NewGuid():N}"[..30],
            Name = template.Name,
            Category = category,
            Kind = CatalogItemKind.ManagedService,
            BillingCycle = "monthly",
            MinQuantity = 1,
            MaxQuantity = 1,
            IsPublished = true,
            PricingModel = CatalogPricingModel.PercentOfStatement,
            ServiceLine = template.ServiceLine,
            PercentOfStatement = template.Percent,
        };
        db.CatalogItems.Add(item);
        var line = new OrderLine { Kind = OrderLineKind.NewSubscription, CatalogItemId = item.Id, Quantity = 1 };
        line.SnapshotItem(item);
        var order = new Order { OrganizationId = orgId, Number = $"ORD-{Guid.NewGuid():N}"[..20], Status = OrderStatus.Provisioned, Lines = [line] };
        db.Orders.Add(order);
        db.AddActiveEnrollment(orgId, order, line, DateTimeOffset.UtcNow.AddDays(-30));
        db.ProvisioningOperations.Add(new ProvisioningOperation
        {
            OrderId = order.Id,
            OrderLineId = line.Id,
            OrganizationId = orgId,
            Kind = OrderLineKind.NewSubscription,
            Mode = ProvisioningMode.Live,
            Status = ProvisioningStatus.Succeeded,
            CompletedAt = DateTimeOffset.UtcNow.AddDays(-30),
        });
        return await db.SaveChangesAsync();
    });

    private async Task<(Organization WithPlan, Organization WithoutPlan)> SeedAsync()
    {
        var withPlan = await OrgAsync("Alfa con plan");
        var withoutPlan = await OrgAsync("Beta sin plan");
        await DeliverPlanAsync(withPlan.Id);
        await CaseAsync(withPlan.Id, SupportSeverity.Critical, SupportCaseStatus.New, 0, "=HYPERLINK(\"x\")");
        await CaseAsync(withPlan.Id, SupportSeverity.Low, SupportCaseStatus.WaitingCustomer, 10);
        await CaseAsync(withPlan.Id, SupportSeverity.Medium, SupportCaseStatus.Closed, 40);
        await CaseAsync(withoutPlan.Id, SupportSeverity.High, SupportCaseStatus.InProgress, 45);
        await CaseAsync(withoutPlan.Id, SupportSeverity.Medium, SupportCaseStatus.Resolved, 2);
        return (withPlan, withoutPlan);
    }

    [Fact]
    public async Task Dashboard_CountsOpenCasesByUrgencyAndAge_PerCustomer_AndManagedPlan()
    {
        var (withPlan, withoutPlan) = await SeedAsync();

        var board = await _factory.CreateClientAs(TestUser.Operator()).GetFromJsonAsync<SupportDashboardDto>("/api/v1/support/dashboard", Json);

        Assert.Equal((3, 2, 2), (board!.OpenCases, board.UrgentOpenCases, board.ClosedCases));
        Assert.Equal((1, 1), (board.CustomersWithPlan, board.CustomersWithoutPlan));
        Assert.False(board.GdapAvailable);
        var bySeverity = board.OpenBySeverity.ToDictionary(s => s.Severity, s => s.Count);
        Assert.Equal((1, 1, 0, 1), (bySeverity[SupportSeverity.Critical], bySeverity[SupportSeverity.High], bySeverity[SupportSeverity.Medium], bySeverity[SupportSeverity.Low]));
        Assert.Equal(SupportSeverity.Critical, board.OpenBySeverity[0].Severity);
        Assert.Equal(new[] { 1, 0, 0, 1, 1 }, board.OpenByAge.Select(b => b.Count));

        var alfa = board.Customers.Single(c => c.OrganizationId == withPlan.Id);
        Assert.True(alfa.HasManagedPlan);
        Assert.Equal(["Microsoft 365 · Enterprise"], alfa.ManagedPlans);
        Assert.Equal((2, 1, 1), (alfa.OpenCases, alfa.UrgentOpenCases, alfa.ClosedCases));
        Assert.Null(alfa.Gdap);
        var beta = board.Customers.Single(c => c.OrganizationId == withoutPlan.Id);
        Assert.False(beta.HasManagedPlan);
        Assert.Equal((1, 1, 1), (beta.OpenCases, beta.UrgentOpenCases, beta.ClosedCases));
        Assert.True(beta.OldestOpenAt < DateTimeOffset.UtcNow.AddDays(-44));

        // Most urgent first, then oldest.
        Assert.Equal([SupportSeverity.Critical, SupportSeverity.High, SupportSeverity.Low], board.OpenCaseList.Select(c => c.Severity));
        Assert.Equal(45, board.OpenCaseList[1].AgeDays);
        Assert.Equal("Beta sin plan", board.OpenCaseList[1].OrganizationName);
    }

    [Fact]
    public async Task Dashboard_IsPartnerOnly()
    {
        await SeedAsync();
        var customer = _factory.CreateClientAs(TestUser.Customer());
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync("/api/v1/support/dashboard")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync("/api/v1/support/dashboard/export")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _factory.CreateClientAs(TestUser.Finance()).GetAsync("/api/v1/support/dashboard")).StatusCode);
    }

    [Fact]
    public async Task Export_CustomersAndCases_AsSafeCsv()
    {
        await SeedAsync();
        var op = _factory.CreateClientAs(TestUser.Operator());

        var customers = await op.GetAsync("/api/v1/support/dashboard/export");
        Assert.Equal("text/csv", customers.Content.Headers.ContentType!.MediaType);
        var customersCsv = Encoding.UTF8.GetString(await customers.Content.ReadAsByteArrayAsync()).TrimStart('\uFEFF');
        var lines = customersCsv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).SelectMany(l => l.Split('\n', StringSplitOptions.RemoveEmptyEntries)).ToList();
        Assert.Equal("organization,tenantId,hasManagedPlan,managedPlans,openCases,urgentOpenCases,closedCases,oldestOpenAtUtc", lines[0]);
        Assert.Equal(3, lines.Count);
        Assert.Contains(lines, l => l.StartsWith("Alfa con plan,", StringComparison.Ordinal) && l.Contains("Microsoft 365 · Enterprise") && l.Contains(",true,"));

        var cases = await op.GetAsync("/api/v1/support/dashboard/export?view=cases");
        var casesCsv = Encoding.UTF8.GetString(await cases.Content.ReadAsByteArrayAsync());
        Assert.Contains("number,subject,organization,hasManagedPlan,severity,status,level,createdAtUtc,ageDays,assignedTo", casesCsv);
        Assert.Contains("Critical", casesCsv);
        // CSV injection: a subject starting with "=" never reaches the spreadsheet as a formula.
        Assert.DoesNotContain(",=HYPERLINK", casesCsv);
        Assert.DoesNotContain("Closed", casesCsv);
    }

    [Fact]
    public async Task GdapColumn_AppearsWhenASourceIsRegistered()
    {
        var tenant = Guid.NewGuid();
        await OrgAsync("Gamma", tenant);
        await OrgAsync("Delta");
        using var host = _factory.WithWebHostBuilder(b => b.ConfigureServices(s =>
            s.AddSingleton<ISupportDashboardGdapSource>(new StubGdap(new Dictionary<Guid, string> { [tenant] = "Pending" }))));
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, Guid.NewGuid().ToString());
        client.DefaultRequestHeaders.Add(TestAuthHandler.RolesHeader, Security.PartnerRoles.PartnerOperator);

        var board = await client.GetFromJsonAsync<SupportDashboardDto>("/api/v1/support/dashboard", Json);

        Assert.True(board!.GdapAvailable);
        Assert.Equal("Pending", board.Customers.Single(c => c.Name == "Gamma").Gdap);
        Assert.Equal("None", board.Customers.Single(c => c.Name == "Delta").Gdap);
        var csv = await client.GetStringAsync("/api/v1/support/dashboard/export");
        Assert.Contains(",gdap", csv);
    }

    [Fact]
    public async Task ActiveByOrganization_MatchesPerOrganizationQuery()
    {
        var (withPlan, withoutPlan) = await SeedAsync();
        var (all, one, none) = await _factory.WithDbAsync(async db => (
            await ManagedServicePlans.ActiveByOrganizationAsync(db, null, DateTimeOffset.MaxValue, CancellationToken.None),
            await ManagedServicePlans.ActiveAsync(db, withPlan.Id, DateTimeOffset.MaxValue, CancellationToken.None),
            await ManagedServicePlans.ActiveAsync(db, withoutPlan.Id, DateTimeOffset.MaxValue, CancellationToken.None)));
        Assert.Equal(one, all[withPlan.Id]);
        Assert.Empty(none);
        Assert.False(all.ContainsKey(withoutPlan.Id));
    }

    private sealed class StubGdap(IReadOnlyDictionary<Guid, string> states) : ISupportDashboardGdapSource
    {
        public Task<IReadOnlyDictionary<Guid, string>?> StatesAsync(AppDbContext db, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<Guid, string>?>(states);
    }
}
