using System.Net;
using System.Net.Http.Json;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Gdap;
using CspCommerce.Api.Organizations;
using CspCommerce.Api.PartnerCenter;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Tests;

/// <summary>GDAP-01: state calculation (portal-soporte «GdapCalculo»).</summary>
public class GdapCalculatorTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 18, 12, 0, 0, TimeSpan.Zero);

    private static GdapRelationshipView R(string status, int? endInDays = null, bool auto = false) =>
        new(status, endInDays is { } d ? Now.AddDays(d) : null, auto);

    [Fact]
    public void Active_WithAutoExtension_IsActive_EvenIfEndingSoon()
    {
        var s = GdapCalculator.Evaluate([R("active", 5, auto: true)], Now);
        Assert.Equal((GdapState.Active, true), (s.State, s.AutoExtends));
        Assert.True(s.IsActive);
    }

    [Fact]
    public void Active_EndingWithin30Days_WithoutAutoExtension_IsExpiring()
    {
        Assert.Equal(GdapState.Expiring, GdapCalculator.Evaluate([R("active", 20)], Now).State);
        Assert.Equal(GdapState.Active, GdapCalculator.Evaluate([R("active", 45)], Now).State);
        Assert.Equal(GdapState.Expiring, GdapCalculator.Evaluate([R("expiring", 3)], Now).State);
    }

    [Fact]
    public void BestRelationshipWins_LatestEnd()
    {
        var s = GdapCalculator.Evaluate([R("expired", -10), R("active", 100), R("active", 200)], Now);
        Assert.Equal(GdapState.Active, s.State);
        Assert.Equal(Now.AddDays(200), s.EndsAt);
    }

    [Fact]
    public void PendingExpiredAndNone()
    {
        Assert.Equal(GdapState.Pending, GdapCalculator.Evaluate([R("approvalpending"), R("expired", -3)], Now).State);
        Assert.Equal(GdapState.Pending, GdapCalculator.Evaluate([R("activating")], Now).State);
        var expired = GdapCalculator.Evaluate([R("terminated", -40), R("expired", -3)], Now);
        Assert.Equal((GdapState.Expired, Now.AddDays(-3)), (expired.State, expired.EndsAt));
        // An "active" status past its end date is no longer active.
        Assert.Equal(GdapState.Expired, GdapCalculator.Evaluate([R("active", -1)], Now).State);
        // A "created" relationship was never sent to the customer.
        Assert.Equal(GdapState.None, GdapCalculator.Evaluate([R("created")], Now).State);
        Assert.Equal(GdapState.None, GdapCalculator.Evaluate([], Now).State);
    }

    [Theory]
    [InlineData("P180D", true)]
    [InlineData("PT0S", false)]
    [InlineData("P0D", false)]
    [InlineData(null, false)]
    public void AutoExtends_FromDuration(string? duration, bool expected) => Assert.Equal(expected, GdapCalculator.AutoExtends(duration));
}

/// <summary>GDAP-01: read after the customer sync with a simulated Microsoft Graph, customer card and console column/filter.</summary>
public sealed class GdapSyncTests : IDisposable
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;

    private readonly ApiFactory _factory = new() { Settings = { ["Gdap:Enabled"] = "true" } };
    private readonly Guid _active = Guid.NewGuid();
    private readonly Guid _pending = Guid.NewGuid();
    private readonly Guid _expired = Guid.NewGuid();
    private readonly Guid _none = Guid.NewGuid();

    public GdapSyncTests()
    {
        _factory.PartnerCenter.Customers.AddRange([
            FakePartnerCenter.Customer(_active, "Cliente Activo"),
            FakePartnerCenter.Customer(_pending, "Cliente Pendiente"),
            FakePartnerCenter.Customer(_expired, "Cliente Vencido"),
            FakePartnerCenter.Customer(_none, "Cliente Sin GDAP"),
        ]);
        var now = DateTimeOffset.UtcNow;
        _factory.GdapGraph.Add(_active, "active", now.AddDays(300), "P180D");
        _factory.GdapGraph.Add(_active, "expired", now.AddDays(-400));
        _factory.GdapGraph.Add(_pending, "approvalPending");
        _factory.GdapGraph.Add(_expired, "expired", now.AddDays(-5));
        _factory.GdapGraph.Add(null, "created"); // relationship without customer: ignored
    }

    public void Dispose() => _factory.Dispose();

    private async Task<SyncRunDto> SyncCustomersAsync()
    {
        var client = _factory.CreateClientAs(TestUser.Operator());
        var start = await client.PostAsync("/api/v1/partner-center/sync/customers", null);
        Assert.Equal(HttpStatusCode.Accepted, start.StatusCode);
        var run = (await start.Content.ReadFromJsonAsync<SyncRunDto>(Json))!;
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            run = (await client.GetFromJsonAsync<SyncRunDto>($"/api/v1/partner-center/sync/runs/{run.Id}", Json))!;
            if (run.Status is not (SyncStatus.Pending or SyncStatus.Running))
            {
                return run;
            }
            await Task.Delay(50);
        }
        throw new TimeoutException("Customer sync did not finish.");
    }

    private Task<Guid> OrgIdAsync(Guid tenant) =>
        _factory.WithDbAsync(db => db.Organizations.Where(o => o.PartnerCenterTenantId == tenant).Select(o => o.Id).SingleAsync());

    private async Task<HttpClient> CustomerOfAsync(Guid tenant)
    {
        var user = TestUser.FromCustomerTenant(tenant);
        var orgId = await OrgIdAsync(tenant);
        await _factory.WithDbAsync(async db =>
        {
            db.OrganizationMemberships.Add(new OrganizationMembership { OrganizationId = orgId, UserObjectId = user.ObjectId, Role = OrganizationRole.CustomerUser });
            return await db.SaveChangesAsync();
        });
        return _factory.CreateClientAs(user);
    }

    private async Task<Dictionary<string, GdapState?>> ConsoleStatesAsync(string query = "")
    {
        var page = await _factory.CreateClientAs(TestUser.Operator())
            .GetFromJsonAsync<PagedResult<OrganizationDto>>($"/api/v1/organizations?pageSize=100{query}", Json);
        return page!.Items.ToDictionary(o => o.Name, o => o.Gdap?.State);
    }

    [Fact]
    public async Task CustomerSync_ReadsGdap_AndStoresRelationshipsLinkedToOrganizations()
    {
        var run = await SyncCustomersAsync();

        Assert.Equal(SyncStatus.Succeeded, run.Status);
        Assert.True(_factory.GdapGraph.Requests.Count >= 2, "follows @odata.nextLink");
        var (rows, read) = await _factory.WithDbAsync(async db => (await db.GdapRelationships.ToListAsync(), await db.GdapReads.SingleAsync()));
        Assert.Equal(4, rows.Count);
        Assert.All(rows, r => Assert.NotNull(r.OrganizationId));
        Assert.True(read.Succeeded);
        Assert.Equal((4, 3), (read.RelationshipsRead, read.CustomersRead));
        Assert.Contains(rows, r => r.Status == "approvalpending");

        Assert.Equal(new Dictionary<string, GdapState?>
        {
            ["Cliente Activo"] = GdapState.Active,
            ["Cliente Pendiente"] = GdapState.Pending,
            ["Cliente Vencido"] = GdapState.Expired,
            ["Cliente Sin GDAP"] = GdapState.None,
        }, await ConsoleStatesAsync());
    }

    [Fact]
    public async Task SupportDashboard_ShowsGdapColumn_FromTheMirror()
    {
        var operatorClient = _factory.CreateClientAs(TestUser.Operator());
        var run = await SyncCustomersAsync();
        Assert.Equal(SyncStatus.Succeeded, run.Status);

        var board = (await operatorClient.GetFromJsonAsync<CspCommerce.Api.Support.SupportDashboardDto>("/api/v1/support/dashboard", Json))!;

        Assert.True(board.GdapAvailable);
        Assert.Equal(new Dictionary<string, string?>
        {
            ["Cliente Activo"] = "Active",
            ["Cliente Pendiente"] = "Pending",
            ["Cliente Vencido"] = "Expired",
            ["Cliente Sin GDAP"] = "None",
        }, board.Customers.ToDictionary(c => c.Name, c => c.Gdap));
        Assert.Contains(",gdap", await operatorClient.GetStringAsync("/api/v1/support/dashboard/export"));
    }

    [Fact]
    public async Task Console_FiltersByGdapState_AndSummaryCountsCustomers()
    {
        await SyncCustomersAsync();

        Assert.Equal(["Cliente Pendiente"], (await ConsoleStatesAsync("&gdap=Pending")).Keys);
        Assert.Equal(["Cliente Sin GDAP"], (await ConsoleStatesAsync("&gdap=None")).Keys);

        var summary = await _factory.CreateClientAs(TestUser.Operator()).GetFromJsonAsync<GdapOverviewDto>("/api/v1/gdap/summary", Json);
        Assert.True(summary!.Enabled && summary.Verified);
        Assert.Equal(true, summary.LastAttemptSucceeded);
        var counts = summary.Customers.ToDictionary(c => c.State, c => c.Count);
        Assert.Equal((1, 1, 1, 1), (counts[GdapState.Active], counts[GdapState.Pending], counts[GdapState.Expired], counts[GdapState.None]));

        var forbidden = await _factory.CreateClientAs(TestUser.Customer()).GetAsync("/api/v1/gdap/summary");
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }

    [Fact]
    public async Task Customer_SeesOwnState_OnlyForOwnOrganization()
    {
        await SyncCustomersAsync();
        var customer = await CustomerOfAsync(_active);

        var own = await customer.GetFromJsonAsync<GdapStatusDto>($"/api/v1/organizations/{await OrgIdAsync(_active)}/gdap", Json);
        Assert.True(own!.Enabled);
        Assert.Equal((GdapState.Active, true), (own.State, own.AutoExtends));
        Assert.NotNull(own.EndsAt);
        Assert.NotNull(own.CheckedAt);

        var other = await customer.GetAsync($"/api/v1/organizations/{await OrgIdAsync(_pending)}/gdap");
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);

        // Customers never get the GDAP column of the console list.
        var list = await customer.GetFromJsonAsync<PagedResult<OrganizationDto>>("/api/v1/organizations", Json);
        Assert.All(list!.Items, o => Assert.Null(o.Gdap));
    }

    [Fact]
    public async Task GraphDenied_DoesNotFailCustomerSync_RecordsSafeError_AndShowsUnverified()
    {
        _factory.GdapGraph.Failure = HttpStatusCode.Forbidden;

        var run = await SyncCustomersAsync();

        Assert.Equal(SyncStatus.Succeeded, run.Status);
        var read = await _factory.WithDbAsync(db => db.GdapReads.SingleAsync());
        Assert.False(read.Succeeded);
        Assert.Contains("DelegatedAdminRelationship.Read.All", read.Error);
        Assert.Contains("Authorization_RequestDenied", read.Error);
        Assert.DoesNotContain("1234", read.Error); // Graph's message is never stored
        Assert.All((await ConsoleStatesAsync()).Values, s => Assert.Equal(GdapState.Unverified, s));

        var summary = await _factory.CreateClientAs(TestUser.Operator()).GetFromJsonAsync<GdapOverviewDto>("/api/v1/gdap/summary", Json);
        Assert.False(summary!.Verified);
        Assert.Equal(false, summary.LastAttemptSucceeded);
        Assert.NotNull(summary.LastError);
    }

    [Fact]
    public async Task LaterFailedRead_KeepsLastGoodRead_AndRereadIsNotAuditedAgain()
    {
        await SyncCustomersAsync();
        var audits = await _factory.WithDbAsync(db => db.AuditEntries.CountAsync(a => a.EntityType == nameof(GdapRelationship)));

        await SyncCustomersAsync(); // same data: only LastSyncedAt moves
        Assert.Equal(audits, await _factory.WithDbAsync(db => db.AuditEntries.CountAsync(a => a.EntityType == nameof(GdapRelationship))));

        _factory.GdapGraph.Failure = HttpStatusCode.ServiceUnavailable;
        await SyncCustomersAsync();

        Assert.Equal(GdapState.Active, (await ConsoleStatesAsync())["Cliente Activo"]);
        Assert.Equal(3, await _factory.WithDbAsync(db => db.GdapReads.CountAsync()));
    }

    /// <summary>
    /// API-PG-01: Graph dates carry 100 ns (7 digits) and PostgreSQL keeps 1 µs. A re-read of the same relationship must not
    /// look like a change (no rewrite, no new audit entry) whatever the last digit is; on SQLite it never did.
    /// </summary>
    [Fact]
    public async Task RereadOfADateWithSubMicrosecondDigits_IsNotAChange()
    {
        var end = new DateTimeOffset(2027, 3, 4, 5, 6, 7, TimeSpan.Zero).AddTicks(1234567);
        Assert.NotEqual(0, end.Ticks % TimeSpan.TicksPerMicrosecond);
        _factory.GdapGraph.Add(_none, "active", end, "P180D");
        await SyncCustomersAsync();
        var audits = await _factory.WithDbAsync(db => db.AuditEntries.CountAsync(a => a.EntityType == nameof(GdapRelationship)));

        await SyncCustomersAsync();

        Assert.Equal(audits, await _factory.WithDbAsync(db => db.AuditEntries.CountAsync(a => a.EntityType == nameof(GdapRelationship))));
        var stored = await _factory.WithDbAsync(db => db.GdapRelationships.Where(r => r.CustomerTenantId == _none).Select(r => r.EndsAt).SingleAsync());
        Assert.Equal(end.AddTicks(-7), stored);
    }

    [Theory]
    [InlineData("2027-03-04T05:06:07.1234567Z", "2027-03-04T05:06:07.1234560Z")]
    [InlineData("2027-03-04T05:06:07.123456Z", "2027-03-04T05:06:07.1234560Z")]
    [InlineData("2027-03-04T00:00:00-06:00", "2027-03-04T06:00:00.0000000Z")]
    public void GraphDates_AreReadInUtc_AtTheDatabasePrecision(string graph, string expected)
    {
        using var doc = System.Text.Json.JsonDocument.Parse($$"""{"id":"r1","status":"active","endDateTime":"{{graph}}"}""");
        var parsed = GdapGraphClient.Parse(doc.RootElement)!;
        Assert.Equal(expected, parsed.EndsAt!.Value.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(TimeSpan.Zero, parsed.EndsAt.Value.Offset);
    }

    [Fact]
    public async Task EmptyAnswer_IsNotTrusted()
    {
        _factory.GdapGraph.Relationships.RemoveAll(r => r["customer"] is not null);

        await SyncCustomersAsync();

        var read = await _factory.WithDbAsync(db => db.GdapReads.SingleAsync());
        Assert.False(read.Succeeded);
        Assert.All((await ConsoleStatesAsync()).Values, s => Assert.Equal(GdapState.Unverified, s));
    }

    [Fact]
    public async Task NextLinkToAnotherHost_IsRejected()
    {
        _factory.GdapGraph.NextLinkHost = "evil.example";

        await SyncCustomersAsync();

        var read = await _factory.WithDbAsync(db => db.GdapReads.SingleAsync());
        Assert.False(read.Succeeded);
        Assert.DoesNotContain(_factory.GdapGraph.Requests, u => u.Host == "evil.example");
        Assert.Equal(0, await _factory.WithDbAsync(db => db.GdapRelationships.CountAsync()));
    }
}

/// <summary>GDAP-01: with Gdap:Enabled off (the default) nothing calls Graph and the portal hides GDAP.</summary>
public sealed class GdapDisabledTests : IDisposable
{
    private readonly ApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Off_NoGraphCalls_AndEndpointsSayDisabled()
    {
        var tenant = Guid.NewGuid();
        _factory.PartnerCenter.Customers.Add(FakePartnerCenter.Customer(tenant, "Cliente"));
        _factory.GdapGraph.Add(tenant, "active", DateTimeOffset.UtcNow.AddDays(100));
        var op = _factory.CreateClientAs(TestUser.Operator());
        var start = await op.PostAsync("/api/v1/partner-center/sync/customers", null);
        var run = (await start.Content.ReadFromJsonAsync<SyncRunDto>(HttpClientJson.Options))!;
        for (var i = 0; i < 300 && run.Status is SyncStatus.Pending or SyncStatus.Running; i++)
        {
            await Task.Delay(50);
            run = (await op.GetFromJsonAsync<SyncRunDto>($"/api/v1/partner-center/sync/runs/{run.Id}", HttpClientJson.Options))!;
        }

        Assert.Equal(SyncStatus.Succeeded, run.Status);
        Assert.Empty(_factory.GdapGraph.Requests);
        var summary = await op.GetFromJsonAsync<GdapOverviewDto>("/api/v1/gdap/summary", HttpClientJson.Options);
        Assert.False(summary!.Enabled);
        var list = await op.GetFromJsonAsync<PagedResult<OrganizationDto>>("/api/v1/organizations", HttpClientJson.Options);
        Assert.All(list!.Items, o => Assert.Null(o.Gdap));
        var orgId = list.Items.Single().Id;
        var status = await op.GetFromJsonAsync<GdapStatusDto>($"/api/v1/organizations/{orgId}/gdap", HttpClientJson.Options);
        Assert.False(status!.Enabled);
    }
}
