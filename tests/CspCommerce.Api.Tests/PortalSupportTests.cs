using System.Net;
using System.Net.Http.Json;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Security;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.AspNetCore.Hosting;

namespace CspCommerce.Api.Tests;

public class PortalSupportTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;

    [Fact]
    public async Task Me_ReturnsOnlyOwnMemberships()
    {
        var alice = TestUser.Customer();
        var org = await factory.SeedOrganizationAsync("Me A " + Guid.NewGuid(), (alice.ObjectId, OrganizationRole.CustomerAdmin));
        await factory.SeedOrganizationAsync("Me B " + Guid.NewGuid(), (Guid.NewGuid(), OrganizationRole.CustomerAdmin));

        var me = await factory.CreateClientAs(alice).GetFromJsonAsync<MeDto>("/api/v1/me", Json);

        Assert.NotNull(me);
        Assert.Equal(alice.ObjectId, me.ObjectId);
        Assert.False(me.IsPartnerStaff);
        Assert.Empty(me.PartnerRoles);
        Assert.Equal([(org.Id, OrganizationRole.CustomerAdmin)], me.Organizations.Select(o => (o.Id, o.Role)));
    }

    [Fact]
    public async Task Me_ReportsPartnerRoles()
    {
        var me = await factory.CreateClientAs(TestUser.Operator()).GetFromJsonAsync<MeDto>("/api/v1/me", Json);

        Assert.True(me!.IsPartnerStaff);
        Assert.Equal([PartnerRoles.PartnerOperator], me.PartnerRoles);
    }

    [Fact]
    public async Task PartnerQueue_IsStaffOnly()
    {
        var customer = await factory.CreateClientAs(TestUser.Customer()).GetAsync("/api/v1/orders");
        var staff = await factory.CreateClientAs(TestUser.Finance()).GetAsync("/api/v1/orders");

        Assert.Equal(HttpStatusCode.Forbidden, customer.StatusCode);
        Assert.Equal(HttpStatusCode.OK, staff.StatusCode);
    }

    [Fact]
    public async Task Cors_AllowsOnlyConfiguredOrigins()
    {
        using var configured = factory.WithWebHostBuilder(b => b.UseSetting("Cors:AllowedOrigins:0", "https://portal.example.test"));
        var client = configured.CreateClient();

        async Task<string?> PreflightAsync(string origin)
        {
            var request = new HttpRequestMessage(HttpMethod.Options, "/api/v1/me");
            request.Headers.Add("Origin", origin);
            request.Headers.Add("Access-Control-Request-Method", "GET");
            request.Headers.Add("Access-Control-Request-Headers", "authorization");
            var response = await client.SendAsync(request);
            return response.Headers.TryGetValues("Access-Control-Allow-Origin", out var v) ? v.Single() : null;
        }

        Assert.Equal("https://portal.example.test", await PreflightAsync("https://portal.example.test"));
        Assert.Null(await PreflightAsync("https://evil.example.test"));
    }
}
