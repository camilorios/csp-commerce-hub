using System.Net;
using System.Net.Http.Json;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Marketplace;
using CspCommerce.Api.Tests.Infrastructure;

namespace CspCommerce.Api.Tests;

public sealed class QuoteRequestTests : IDisposable
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;
    private readonly ApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Customers_RequestQuotes_ForTheirOrganizationOnly_AndPartnerFollowsUp()
    {
        var user = TestUser.Customer();
        var outsider = TestUser.Customer();
        var org = await _factory.SeedOrganizationAsync("Contoso " + Guid.NewGuid(), (user.ObjectId, OrganizationRole.CustomerUser));
        var other = await _factory.SeedOrganizationAsync("Fabrikam " + Guid.NewGuid(), (outsider.ObjectId, OrganizationRole.CustomerAdmin));
        var client = _factory.CreateClientAs(user);
        var request = new CreateQuoteRequest("Implementación: gestión de dispositivos", "Business Premium para 120 usuarios", 120, "use-case:devices");

        var created = await client.PostAsJsonAsync($"/api/v1/organizations/{org.Id}/quote-requests", request, Json);
        var invalid = await client.PostAsJsonAsync($"/api/v1/organizations/{org.Id}/quote-requests", request with { Subject = "x" }, Json);
        var foreign = await client.PostAsJsonAsync($"/api/v1/organizations/{other.Id}/quote-requests", request, Json);
        var quote = (await created.Content.ReadFromJsonAsync<QuoteRequestDto>(Json))!;
        var outsiderList = await _factory.CreateClientAs(outsider).GetFromJsonAsync<List<QuoteRequestDto>>($"/api/v1/organizations/{other.Id}/quote-requests", Json);
        var customerCannotList = await client.GetAsync("/api/v1/quote-requests");
        var customerCannotUpdate = await client.PostAsJsonAsync($"/api/v1/quote-requests/{quote.Id}/status", new UpdateQuoteStatusRequest(QuoteStatus.Won), Json);

        var op = _factory.CreateClientAs(TestUser.Operator());
        var inbox = await op.GetFromJsonAsync<List<QuoteRequestDto>>("/api/v1/quote-requests?status=New", Json);
        var updated = await op.PostAsJsonAsync($"/api/v1/quote-requests/{quote.Id}/status", new UpdateQuoteStatusRequest(QuoteStatus.InProgress), Json);
        var mine = await client.GetFromJsonAsync<List<QuoteRequestDto>>($"/api/v1/organizations/{org.Id}/quote-requests", Json);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal((org.Name, 120, QuoteStatus.New), (quote.OrganizationName, quote.UserCount, quote.Status));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Empty(outsiderList!);
        Assert.Equal(HttpStatusCode.Forbidden, customerCannotList.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, customerCannotUpdate.StatusCode);
        Assert.Contains(inbox!, q => q.Id == quote.Id);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Equal(QuoteStatus.InProgress, mine!.Single().Status);
    }
}
