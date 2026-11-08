using System.Net;
using System.Net.Http.Json;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Security;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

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
    private const string PortalOrigin = "https://portal.example.test";

    /// <summary>A browser preflight from the portal origin; returns the status and the allowed methods (empty = blocked).</summary>
    private static async Task<(HttpStatusCode Status, string? AllowOrigin, string[] AllowMethods)> PreflightAsync(HttpClient client, string method, string path)
    {
        var request = new HttpRequestMessage(HttpMethod.Options, path);
        request.Headers.Add("Origin", PortalOrigin);
        request.Headers.Add("Access-Control-Request-Method", method);
        request.Headers.Add("Access-Control-Request-Headers", "authorization,content-type,x-correlation-id");
        var response = await client.SendAsync(request);
        var origin = response.Headers.TryGetValues("Access-Control-Allow-Origin", out var o) ? o.Single() : null;
        var methods = response.Headers.TryGetValues("Access-Control-Allow-Methods", out var m)
            ? m.SelectMany(v => v.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)).ToArray()
            : [];
        return (response.StatusCode, origin, methods);
    }

    // Diagnóstico v2 V2-01: one preflight per verb the portal uses; PATCH was missing and the browser blocked editing
    // the quantity of a cart line (PATCH /orders/{id}/lines/{lineId}).
    [Theory]
    [InlineData("GET", "/api/v1/me")]
    [InlineData("POST", "/api/v1/organizations/00000000-0000-0000-0000-000000000001/orders/draft")]
    [InlineData("PUT", "/api/v1/marketplace/admin/items/00000000-0000-0000-0000-000000000004")]
    [InlineData("PATCH", "/api/v1/organizations/00000000-0000-0000-0000-000000000001/orders/00000000-0000-0000-0000-000000000002/lines/00000000-0000-0000-0000-000000000003")]
    [InlineData("DELETE", "/api/v1/organizations/00000000-0000-0000-0000-000000000001/orders/00000000-0000-0000-0000-000000000002/lines/00000000-0000-0000-0000-000000000003")]
    public async Task Cors_Preflight_AllowsEveryVerbThePortalUses(string method, string path)
    {
        using var configured = factory.WithWebHostBuilder(b => b.UseSetting("Cors:AllowedOrigins:0", PortalOrigin));
        var client = configured.CreateClient();

        var (status, origin, methods) = await PreflightAsync(client, method, path);

        Assert.Equal(HttpStatusCode.NoContent, status);
        Assert.Equal(PortalOrigin, origin);
        Assert.Contains(method, methods, StringComparer.OrdinalIgnoreCase);
    }

    // Guards against the next verb: every HTTP method the API maps must pass the portal's preflight.
    [Fact]
    public async Task Cors_Preflight_AllowsEveryMappedHttpMethod()
    {
        using var configured = factory.WithWebHostBuilder(b => b.UseSetting("Cors:AllowedOrigins:0", PortalOrigin));
        var client = configured.CreateClient();
        var mapped = configured.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .SelectMany(e => e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [])
            .Where(m => !HttpMethods.IsOptions(m) && !HttpMethods.IsHead(m))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        Assert.Contains("PATCH", mapped, StringComparer.OrdinalIgnoreCase);
        foreach (var method in mapped)
        {
            var (_, _, methods) = await PreflightAsync(client, method, "/api/v1/me");
            Assert.True(methods.Contains(method, StringComparer.OrdinalIgnoreCase), $"CORS does not allow {method}, which the API maps.");
        }
    }
}
