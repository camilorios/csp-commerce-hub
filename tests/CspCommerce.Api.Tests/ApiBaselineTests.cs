using System.Net;
using System.Text.Json;
using CspCommerce.Api.Tests.Infrastructure;

namespace CspCommerce.Api.Tests;

public class ApiBaselineTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private readonly HttpClient _client = factory.CreateClientAs(TestUser.Customer());

    [Fact]
    public async Task Health_ReturnsHealthy()
    {
        var response = await _client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("healthy", body.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Catalog_IsSampleModeAndNeverPurchasable()
    {
        var response = await _client.GetAsync("/api/v1/catalog");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("sample", body.RootElement.GetProperty("mode").GetString());
        var products = body.RootElement.GetProperty("products").EnumerateArray().ToList();
        Assert.NotEmpty(products);
        // Safety invariant: no purchase action may be exposed until provisioning safeguards exist.
        Assert.All(products, p => Assert.False(p.GetProperty("purchasable").GetBoolean()));
    }

    [Fact]
    public async Task Catalog_RequiresAuthentication()
    {
        var response = await factory.CreateClient().GetAsync("/api/v1/catalog");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Health_IsAnonymousAndReadinessChecksDatabase()
    {
        var anonymous = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync("/health")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync("/health/ready")).StatusCode);
    }

    [Fact]
    public async Task CorrelationId_IsEchoedOrGenerated()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/health");
        request.Headers.Add("X-Correlation-ID", "abc12345-test");
        var echoed = await _client.SendAsync(request);
        var generated = await _client.GetAsync("/health");

        Assert.Equal("abc12345-test", echoed.Headers.GetValues("X-Correlation-ID").Single());
        Assert.Matches("^[0-9a-f]{32}$", generated.Headers.GetValues("X-Correlation-ID").Single());
    }

    [Fact]
    public async Task UnknownRoute_ReturnsNotFound()
    {
        var response = await _client.GetAsync("/api/v1/does-not-exist");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
