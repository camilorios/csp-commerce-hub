using System.Net;
using System.Net.Http.Json;
using System.Text;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Organizations;
using CspCommerce.Api.Support;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.Tests;

/// <summary>
/// HOME-01: the customer's «Inicio»: plan per technology, licenses, active cases and the Microsoft service status read from
/// the public feeds (ported from portal-soporte EstadoServicios.cs), cached, with no personal data.
/// </summary>
public sealed class CustomerHomeTests : IDisposable
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;
    private readonly ApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    private const string M365Feed = """
        <?xml version="1.0" encoding="utf-8"?>
        <rss version="2.0"><channel><title>Microsoft 365</title><lastBuildDate>Wed, 18 Nov 2026 20:00:00 Z</lastBuildDate>
          <item><title>Microsoft 365 suite</title><description>Everything is running</description><status>Available</status><pubDate>Wed, 18 Nov 2026 19:00:00 Z</pubDate><link>https://status.cloud.microsoft/</link></item>
          <item><title>Exchange Online &amp;lt;b&amp;gt;delays&amp;lt;/b&amp;gt;</title><description>&lt;p&gt;Some users may see &lt;b&gt;delays&lt;/b&gt; sending mail.&lt;/p&gt;</description><status>Service degradation</status><pubDate>Wed, 18 Nov 2026 19:30:00 Z</pubDate><link>https://evil.example/phish</link></item>
        </channel></rss>
        """;

    private const string AzureFeed = """
        <?xml version="1.0" encoding="utf-8"?>
        <rss version="2.0"><channel><title>Azure Status</title>
          <item><title>Outage: Virtual Machines - East US</title><description>Customers may be unable to start VMs.</description><pubDate>Wed, 18 Nov 2026 18:00:00 GMT</pubDate><link>https://azure.status.microsoft/en-us/status/history/</link></item>
        </channel></rss>
        """;

    private static Task<ServiceStatusFeed.Feed> ReadAsync(string xml) =>
        ServiceStatusFeed.ReadAsync(new MemoryStream(Encoding.UTF8.GetBytes(xml)), CancellationToken.None);

    [Fact]
    public async Task Feed_AvailableIsNormal_IncidentsDegradeOrInterrupt_TextIsCleaned_LinksOnlyToMicrosoft()
    {
        var m365 = ServiceStatusFeed.Evaluate(ServiceStatusFeed.Sources[0], await ReadAsync(M365Feed), stale: false);
        var azure = ServiceStatusFeed.Evaluate(ServiceStatusFeed.Sources[2], await ReadAsync(AzureFeed), stale: false);

        Assert.Equal(ServiceHealth.Degraded, m365.Service.Health);
        var ev = Assert.Single(m365.Events);
        Assert.Equal("Exchange Online delays", ev.Title);
        Assert.Equal("Some users may see delays sending mail.", ev.Description);
        Assert.Equal("https://status.cloud.microsoft/", ev.Link);
        Assert.False(ev.Severe);
        Assert.Equal(new DateTimeOffset(2026, 11, 18, 19, 30, 0, TimeSpan.Zero), m365.Service.UpdatedAt);

        Assert.Equal(ServiceHealth.Outage, azure.Service.Health);
        Assert.True(Assert.Single(azure.Events).Severe);
        Assert.Equal("https://azure.status.microsoft/en-us/status/history/", azure.Events[0].Link);
    }

    [Fact]
    public async Task Feed_RejectsDtd_AndOversizedFeeds()
    {
        const string withDtd = """<?xml version="1.0"?><!DOCTYPE rss [<!ENTITY x SYSTEM "file:///etc/passwd">]><rss><channel><item><title>&x;</title></item></channel></rss>""";
        await Assert.ThrowsAsync<System.Xml.XmlException>(() => ReadAsync(withDtd));
        var huge = "<rss><channel>" + new string(' ', ServiceStatusFeed.MaxBytes + 10) + "</channel></rss>";
        await Assert.ThrowsAsync<InvalidDataException>(() => ReadAsync(huge));
    }

    private sealed class FeedHandler(Dictionary<string, (HttpStatusCode Status, string Body)> responses) : HttpMessageHandler
    {
        public int Calls;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            var (status, body) = responses.TryGetValue(request.RequestUri!.ToString(), out var r) ? r : (HttpStatusCode.NotFound, "");
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/rss+xml") });
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    [Fact]
    public async Task Monitor_CachesTheLastGoodRead_AndKeepsItWhenAFeedFails()
    {
        var responses = new Dictionary<string, (HttpStatusCode, string)>
        {
            [ServiceStatusFeed.Sources[0].Url] = (HttpStatusCode.OK, M365Feed),
            [ServiceStatusFeed.Sources[2].Url] = (HttpStatusCode.OK, AzureFeed),
        };
        var handler = new FeedHandler(responses);
        var clock = new SettableTimeProvider(new DateTimeOffset(2026, 11, 18, 20, 0, 0, TimeSpan.Zero));
        var monitor = new ServiceStatusMonitor(new Factory(handler), Options.Create(new ServiceStatusOptions { StaleAfterMinutes = 30 }), clock,
            NullLogger<ServiceStatusMonitor>.Instance);

        Assert.All(monitor.Current.Services, s => Assert.Equal(ServiceHealth.Unknown, s.Health));
        await monitor.RefreshAsync(CancellationToken.None);

        var first = monitor.Current;
        Assert.Equal(new[] { ServiceHealth.Degraded, ServiceHealth.Unknown, ServiceHealth.Outage }, first.Services.Select(s => s.Health));
        Assert.Equal("Azure", first.Events[0].Source); // severe first
        Assert.Equal(3, handler.Calls);

        // Azure fails for 40 minutes: its last good read stays, marked stale.
        responses[ServiceStatusFeed.Sources[2].Url] = (HttpStatusCode.ServiceUnavailable, "");
        clock.Now = clock.Now.AddMinutes(40);
        await monitor.RefreshAsync(CancellationToken.None);

        var azure = monitor.Current.Services.Single(s => s.Key == "azure");
        Assert.Equal((ServiceHealth.Outage, true), (azure.Health, azure.Stale));
        Assert.False(monitor.Current.Services.Single(s => s.Key == "m365").Stale);
    }

    [Fact]
    public async Task Home_ShowsPlansLicensesAndOwnOpenCases_ForMembersOnly()
    {
        var user = TestUser.Customer();
        var member = TestUser.Customer();
        var org = await _factory.SeedOrganizationAsync("Northwind " + Guid.NewGuid(), (user.ObjectId, OrganizationRole.CustomerAdmin), (member.ObjectId, OrganizationRole.CustomerUser));
        await _factory.WithDbAsync(async db =>
        {
            db.CustomerSubscriptions.AddRange(
                new CustomerSubscription { OrganizationId = org.Id, PartnerCenterSubscriptionId = "s1", OfferName = "Microsoft 365 Business Premium", Quantity = 10, Status = "active", ProductType = "OnlineServicesNCE" },
                new CustomerSubscription { OrganizationId = org.Id, PartnerCenterSubscriptionId = "s2", OfferName = "Microsoft 365 E3", FriendlyName = "E3 ventas", Quantity = 4, Status = "active", ProductType = "OnlineServicesNCE" },
                new CustomerSubscription { OrganizationId = org.Id, PartnerCenterSubscriptionId = "s3", OfferName = "Exchange Online (Plan 1)", Quantity = 7, Status = "suspended", ProductType = "OnlineServicesNCE" },
                new CustomerSubscription { OrganizationId = org.Id, PartnerCenterSubscriptionId = "s4", OfferName = "Azure plan", Quantity = 1, Status = "active", ProductType = "Azure" });
            var mine = new SupportConversation { OrganizationId = org.Id, UserObjectId = user.ObjectId };
            var closed = new SupportConversation { OrganizationId = org.Id, UserObjectId = user.ObjectId };
            var other = new SupportConversation { OrganizationId = org.Id, UserObjectId = member.ObjectId };
            db.SupportConversations.AddRange(mine, closed, other);
            db.SupportCases.AddRange(
                new SupportCase { OrganizationId = org.Id, ConversationId = mine.Id, Number = "SUP-261118-000001", Subject = "No llega el correo", RequestedBy = user.ObjectId, Severity = SupportSeverity.High },
                new SupportCase { OrganizationId = org.Id, ConversationId = closed.Id, Number = "SUP-261118-000002", Subject = "Ya resuelto", RequestedBy = user.ObjectId, Status = SupportCaseStatus.Closed },
                new SupportCase { OrganizationId = org.Id, ConversationId = other.Id, Number = "SUP-261118-000003", Subject = "De otra persona", RequestedBy = other.UserObjectId });
            return await db.SaveChangesAsync();
        });

        var home = (await _factory.CreateClientAs(user).GetFromJsonAsync<CustomerHomeDto>($"/api/v1/organizations/{org.Id}/home", Json))!;

        Assert.Equal(new[] { ManagedServiceLine.Microsoft365, ManagedServiceLine.Azure }, home.Plans.Select(p => p.ServiceLine));
        Assert.All(home.Plans, p => Assert.Null(p.PlanName));
        Assert.Equal((14, 3, true), (home.Licenses.TotalLicenses, home.Licenses.ActiveSubscriptions, home.Licenses.HasAzure));
        Assert.Equal(new[] { "Microsoft 365 Business Premium", "E3 ventas" }, home.Licenses.Top.Select(l => l.Name));
        // SUPPORT-04: a customer admin follows the organization's cases; a member only their own.
        Assert.Equal(2, home.Cases.Open);
        Assert.Equal(new[] { "SUP-261118-000001", "SUP-261118-000003" }, home.Cases.Recent.Select(c => c.Number).Order());
        Assert.Equal(SupportSeverity.High, home.Cases.Recent.Single(c => c.Number == "SUP-261118-000001").Severity);
        var memberHome = (await _factory.CreateClientAs(member).GetFromJsonAsync<CustomerHomeDto>($"/api/v1/organizations/{org.Id}/home", Json))!;
        Assert.Equal(1, memberHome.Cases.Open);
        Assert.Equal("SUP-261118-000003", Assert.Single(memberHome.Cases.Recent).Number);
        Assert.Equal(3, home.ServiceStatus.Services.Count);

        Assert.Equal(HttpStatusCode.NotFound,
            (await _factory.CreateClientAs(TestUser.Customer()).GetAsync($"/api/v1/organizations/{org.Id}/home")).StatusCode);
        var status = await _factory.CreateClientAs(TestUser.Customer()).GetFromJsonAsync<ServiceStatusSnapshotDto>("/api/v1/service-status", Json);
        Assert.Equal(new[] { "m365", "powerplatform", "azure" }, status!.Services.Select(s => s.Key));
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().GetAsync("/api/v1/service-status")).StatusCode);
    }
}
