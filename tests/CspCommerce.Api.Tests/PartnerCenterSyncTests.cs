using System.Net;
using System.Net.Http.Json;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Organizations;
using CspCommerce.Api.PartnerCenter;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Tests;

/// <summary>End-to-end sync through the API, the background worker and the Partner Center simulator. One host per test for isolation.</summary>
public sealed class PartnerCenterSyncTests : IDisposable
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;

    private readonly ApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    private async Task<SyncRunDto> RunSyncAsync(string kind)
    {
        var client = _factory.CreateClientAs(TestUser.Operator());
        var start = await client.PostAsync($"/api/v1/partner-center/sync/{kind}", null);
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
        throw new TimeoutException($"Sync run {run.Id} did not finish.");
    }

    [Fact]
    public async Task CustomerSync_CreatesOrganizations_AndIsIdempotent()
    {
        var ids = Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).ToList();
        _factory.PartnerCenter.Customers.AddRange(ids.Select((id, i) => FakePartnerCenter.Customer(id, $"Synthetic Customer {i}")));

        var first = await RunSyncAsync("customers");
        var auditsAfterFirst = await _factory.WithDbAsync(db => db.AuditEntries.CountAsync(a => a.EntityType == nameof(Organization)));
        var second = await RunSyncAsync("customers");
        var auditsAfterSecond = await _factory.WithDbAsync(db => db.AuditEntries.CountAsync(a => a.EntityType == nameof(Organization)));

        Assert.Equal(SyncStatus.Succeeded, first.Status);
        Assert.Equal((5, 5, 0), (first.ItemsRead, first.ItemsCreated, first.ItemsUpdated));
        Assert.Equal(SyncStatus.Succeeded, second.Status);
        Assert.Equal((5, 0, 0), (second.ItemsRead, second.ItemsCreated, second.ItemsUpdated));
        Assert.Equal(auditsAfterFirst, auditsAfterSecond);

        var orgs = await _factory.WithDbAsync(db => db.Organizations.Where(o => o.PartnerCenterTenantId != null).ToListAsync());
        Assert.Equal(ids.OrderBy(x => x), orgs.Select(o => o.PartnerCenterTenantId!.Value).OrderBy(x => x));
        Assert.All(orgs, o => Assert.Equal("GT", o.CountryCode));
        // All requests carried the run ID as correlation ID; nothing but GETs was sent.
        Assert.All(_factory.PartnerCenter.Requests, r => Assert.Equal(HttpMethod.Get, r.Method));
        Assert.Contains(_factory.PartnerCenter.Requests, r => r.CorrelationId == first.Id.ToString());
    }

    [Fact]
    public async Task CustomerSync_AlignsCountryWithPartnerMarket()
    {
        var id = Guid.NewGuid();
        await _factory.WithDbAsync(async db =>
        {
            db.Organizations.Add(new Organization { Name = "Legacy", CountryCode = "CO", PartnerCenterTenantId = id });
            return await db.SaveChangesAsync();
        });
        _factory.PartnerCenter.Customers.Add(FakePartnerCenter.Customer(id, "Legacy"));

        var run = await RunSyncAsync("customers");

        Assert.Equal(1, run.ItemsUpdated);
        Assert.Equal("GT", (await _factory.WithDbAsync(db => db.Organizations.SingleAsync(o => o.PartnerCenterTenantId == id))).CountryCode);
    }

    [Fact]
    public async Task CustomerSync_UpdatesRenamedCustomer()
    {
        var id = Guid.NewGuid();
        _factory.PartnerCenter.Customers.Add(FakePartnerCenter.Customer(id, "Old Name"));
        await RunSyncAsync("customers");

        _factory.PartnerCenter.Customers[0] = FakePartnerCenter.Customer(id, "New Name");
        var run = await RunSyncAsync("customers");

        Assert.Equal(1, run.ItemsUpdated);
        var org = await _factory.WithDbAsync(db => db.Organizations.SingleAsync(o => o.PartnerCenterTenantId == id));
        Assert.Equal("New Name", org.Name);
    }

    [Fact]
    public async Task SubscriptionSync_IsolatesFailures_AndFlagsMissing()
    {
        var healthy = Guid.NewGuid();
        var broken = Guid.NewGuid();
        _factory.PartnerCenter.Customers.Add(FakePartnerCenter.Customer(healthy, "Healthy"));
        _factory.PartnerCenter.Customers.Add(FakePartnerCenter.Customer(broken, "Broken"));
        _factory.PartnerCenter.Subscriptions[healthy] =
            [FakePartnerCenter.Subscription("sub-1", "Microsoft 365 Business Basic", 10), FakePartnerCenter.Subscription("sub-2", "Microsoft 365 E3", 5)];
        _factory.PartnerCenter.FailingCustomers[broken] = HttpStatusCode.Forbidden;
        await RunSyncAsync("customers");

        var first = await RunSyncAsync("subscriptions");

        Assert.Equal(SyncStatus.CompletedWithErrors, first.Status);
        Assert.Equal((2, 2, 1), (first.ItemsRead, first.ItemsCreated, first.ItemsFailed));
        Assert.Contains("HTTP 403", first.Error);

        // sub-2 removed and sub-1 quantity changed in Partner Center.
        _factory.PartnerCenter.Subscriptions[healthy] = [FakePartnerCenter.Subscription("sub-1", "Microsoft 365 Business Basic", 12)];
        _factory.PartnerCenter.FailingCustomers.Clear();
        var second = await RunSyncAsync("subscriptions");

        Assert.Equal(SyncStatus.Succeeded, second.Status);
        Assert.Equal(2, second.ItemsUpdated);
        var subs = await _factory.WithDbAsync(db => db.CustomerSubscriptions.OrderBy(s => s.PartnerCenterSubscriptionId).ToListAsync());
        Assert.Equal(12, subs[0].Quantity);
        Assert.Null(subs[0].MissingFromSourceSince);
        Assert.NotNull(subs[1].MissingFromSourceSince);
    }

    [Fact]
    public async Task SubscriptionSync_FetchesCustomersConcurrently_WithBoundedParallelism()
    {
        var tenants = Enumerable.Range(0, 12).Select(_ => Guid.NewGuid()).ToList();
        foreach (var (tenant, i) in tenants.Select((t, i) => (t, i)))
        {
            _factory.PartnerCenter.Customers.Add(FakePartnerCenter.Customer(tenant, $"Parallel {i}"));
            _factory.PartnerCenter.Subscriptions[tenant] = [FakePartnerCenter.Subscription($"p-{i}", "Microsoft 365 E3", i + 1)];
        }
        await RunSyncAsync("customers");
        _factory.PartnerCenter.SubscriptionDelay = TimeSpan.FromMilliseconds(150);

        var run = await RunSyncAsync("subscriptions");

        Assert.Equal(SyncStatus.Succeeded, run.Status);
        Assert.Equal((12, 12), (run.ItemsRead, run.ItemsCreated));
        Assert.InRange(_factory.PartnerCenter.MaxConcurrentSubscriptionCalls, 2, 4); // default parallelism = 4
        var quantities = await _factory.WithDbAsync(db => db.CustomerSubscriptions.OrderBy(s => s.Quantity).Select(s => s.Quantity).ToListAsync());
        Assert.Equal(Enumerable.Range(1, 12), quantities);
    }

    [Fact]
    public async Task SubscriptionSync_HonoursTenantAllowlist()
    {
        var testCustomer = Guid.NewGuid();
        var otherCustomer = Guid.NewGuid();
        _factory.PartnerCenter.Customers.Add(FakePartnerCenter.Customer(testCustomer, "Test customer"));
        _factory.PartnerCenter.Customers.Add(FakePartnerCenter.Customer(otherCustomer, "Real customer"));
        _factory.PartnerCenter.Subscriptions[testCustomer] = [FakePartnerCenter.Subscription("t-1", "Microsoft 365 E3")];
        _factory.PartnerCenter.Subscriptions[otherCustomer] = [FakePartnerCenter.Subscription("o-1", "Microsoft 365 E5")];
        await RunSyncAsync("customers");

        using var limited = _factory.WithWebHostBuilder(b => b.UseSetting("PartnerCenter:SubscriptionSyncTenantIds:0", testCustomer.ToString()));
        var client = limited.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, Guid.NewGuid().ToString());
        client.DefaultRequestHeaders.Add(TestAuthHandler.RolesHeader, "PartnerOperator");
        var start = await client.PostAsync("/api/v1/partner-center/sync/subscriptions", null);
        var run = (await start.Content.ReadFromJsonAsync<SyncRunDto>(Json))!;
        for (var i = 0; i < 300 && run.Status is SyncStatus.Pending or SyncStatus.Running; i++)
        {
            await Task.Delay(50);
            run = (await client.GetFromJsonAsync<SyncRunDto>($"/api/v1/partner-center/sync/runs/{run.Id}", Json))!;
        }

        Assert.Equal(SyncStatus.Succeeded, run.Status);
        Assert.Equal(1, run.ItemsRead);
        Assert.DoesNotContain(_factory.PartnerCenter.Requests, r => r.PathAndQuery.Contains(otherCustomer.ToString()));
        var subs = await _factory.WithDbAsync(db => db.CustomerSubscriptions.Select(s => s.PartnerCenterSubscriptionId).ToListAsync());
        Assert.Equal(["t-1"], subs);
    }

    [Fact]
    public async Task Subscriptions_AreTenantIsolated()
    {
        var alice = TestUser.Customer();
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        _factory.PartnerCenter.Customers.Add(FakePartnerCenter.Customer(tenantA, "Tenant A"));
        _factory.PartnerCenter.Customers.Add(FakePartnerCenter.Customer(tenantB, "Tenant B"));
        _factory.PartnerCenter.Subscriptions[tenantA] = [FakePartnerCenter.Subscription("a-1", "Microsoft 365 E3")];
        _factory.PartnerCenter.Subscriptions[tenantB] = [FakePartnerCenter.Subscription("b-1", "Microsoft 365 E5")];
        await RunSyncAsync("customers");
        await RunSyncAsync("subscriptions");
        var (orgA, orgB) = await _factory.WithDbAsync(async db =>
        {
            var a = await db.Organizations.SingleAsync(o => o.PartnerCenterTenantId == tenantA);
            var b = await db.Organizations.SingleAsync(o => o.PartnerCenterTenantId == tenantB);
            db.OrganizationMemberships.Add(new OrganizationMembership { OrganizationId = a.Id, UserObjectId = alice.ObjectId, Role = OrganizationRole.CustomerUser });
            await db.SaveChangesAsync();
            return (a, b);
        });
        var client = _factory.CreateClientAs(alice);

        var own = await client.GetFromJsonAsync<List<SubscriptionDto>>($"/api/v1/organizations/{orgA.Id}/subscriptions", Json);
        var other = await client.GetAsync($"/api/v1/organizations/{orgB.Id}/subscriptions");

        Assert.Equal(["a-1"], own!.Select(s => s.PartnerCenterSubscriptionId));
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
    }

    [Fact]
    public async Task ProductSync_StoresCatalog_VisibleToPartnerStaffOnly()
    {
        _factory.PartnerCenter.Products.Add(("GT", "OnlineServices", new PcProduct("CFQ7TTC0LH18", "Microsoft 365 Business Basic", "Synthetic", new PcProductType("OnlineServicesNCE", null), "Microsoft Corporation")));
        _factory.PartnerCenter.Products.Add(("GT", "OnlineServices", new PcProduct("CFQ7TTC0LFLZ", "Microsoft 365 E5", "Synthetic", new PcProductType("OnlineServicesNCE", null), "Microsoft Corporation")));
        _factory.PartnerCenter.Products.Add(("GT", "MicrosoftAzure", new PcProduct("DZH318Z0BPS6", "Azure plan", "Synthetic", new PcProductType("Azure", null), "Microsoft")));

        var run = await RunSyncAsync("products");
        var staff = await _factory.CreateClientAs(TestUser.Finance())
            .GetFromJsonAsync<PagedResult<ProductDto>>("/api/v1/partner-center/products?search=e5", Json);
        var customer = await _factory.CreateClientAs(TestUser.Customer()).GetAsync("/api/v1/partner-center/products");

        Assert.Equal((3, 3), (run.ItemsRead, run.ItemsCreated));
        Assert.Equal(["CFQ7TTC0LFLZ"], staff!.Items.Select(p => p.ProductId));
        Assert.Equal(HttpStatusCode.Forbidden, customer.StatusCode);
    }

    [Fact]
    public async Task StartSync_RejectsConcurrentRunOfSameKind()
    {
        await _factory.WithDbAsync(async db =>
        {
            db.SyncRuns.Add(new SyncRun { Kind = SyncKind.Customers, Status = SyncStatus.Running });
            return await db.SaveChangesAsync();
        });

        var response = await _factory.CreateClientAs(TestUser.Operator()).PostAsync("/api/v1/partner-center/sync/customers", null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Theory]
    [InlineData("customer")]
    [InlineData("finance")]
    public async Task StartSync_RequiresManagerRole(string who)
    {
        var user = who == "customer" ? TestUser.Customer() : TestUser.Finance();

        var response = await _factory.CreateClientAs(user).PostAsync("/api/v1/partner-center/sync/customers", null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task StartSync_UnknownKind_IsRejected()
    {
        var response = await _factory.CreateClientAs(TestUser.Operator()).PostAsync("/api/v1/partner-center/sync/orders", null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task StartSync_WhenDisabled_Returns503()
    {
        using var disabled = _factory.WithWebHostBuilder(b => b.UseSetting("PartnerCenter:Enabled", "false"));
        var client = disabled.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, Guid.NewGuid().ToString());
        client.DefaultRequestHeaders.Add(TestAuthHandler.RolesHeader, "PartnerOperator");

        var response = await client.PostAsync("/api/v1/partner-center/sync/customers", null);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }
}
