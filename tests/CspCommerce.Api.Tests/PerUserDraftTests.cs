using System.Net;
using System.Net.Http.Json;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Marketplace;
using CspCommerce.Api.Organizations;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Tests;

/// <summary>Diagnóstico P0-01: the cart is per user and "get or create" is idempotent.</summary>
public sealed class PerUserDraftTests : IDisposable
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;
    private readonly ApiFactory _factory = new();
    private readonly TestUser _alice = TestUser.Customer();
    private readonly TestUser _bob = TestUser.Customer();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task TwoUsersOfTheSameOrganization_HaveSeparateCarts()
    {
        var org = await _factory.SeedOrganizationAsync("Contoso " + Guid.NewGuid(),
            (_alice.ObjectId, OrganizationRole.CustomerAdmin), (_bob.ObjectId, OrganizationRole.CustomerUser));
        var alice = _factory.CreateClientAs(_alice);
        var bob = _factory.CreateClientAs(_bob);

        var aliceDraft = (await (await alice.PostAsync($"/api/v1/organizations/{org.Id}/orders/draft", null)).Content.ReadFromJsonAsync<OrderDto>(Json))!;
        var bobDraft = (await (await bob.PostAsync($"/api/v1/organizations/{org.Id}/orders/draft", null)).Content.ReadFromJsonAsync<OrderDto>(Json))!;
        var aliceAgain = (await (await alice.PostAsync($"/api/v1/organizations/{org.Id}/orders/draft", null)).Content.ReadFromJsonAsync<OrderDto>(Json))!;
        var bobSeesDrafts = await bob.GetFromJsonAsync<List<OrderDto>>($"/api/v1/organizations/{org.Id}/orders?status=Draft", Json);
        var bobEditsAlice = await bob.PostAsJsonAsync($"/api/v1/organizations/{org.Id}/orders/{aliceDraft.Id}/lines", new AddOrderLineRequest(Guid.NewGuid(), 1, null, null), Json);
        var bobSubmitsAlice = await bob.PostAsJsonAsync($"/api/v1/organizations/{org.Id}/orders/{aliceDraft.Id}/submit", new OrderActionRequest(aliceDraft.ConcurrencyStamp, null, true), Json);

        Assert.NotEqual(aliceDraft.Id, bobDraft.Id);
        Assert.Equal(aliceDraft.Id, aliceAgain.Id);
        Assert.Equal([bobDraft.Id], bobSeesDrafts!.Select(o => o.Id));
        Assert.Equal(HttpStatusCode.NotFound, bobEditsAlice.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, bobSubmitsAlice.StatusCode);
    }

    [Fact]
    public async Task ConcurrentGetOrCreate_ProducesASingleDraft()
    {
        var org = await _factory.SeedOrganizationAsync("Fabrikam " + Guid.NewGuid(), (_alice.ObjectId, OrganizationRole.CustomerAdmin));

        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ =>
            _factory.CreateClientAs(_alice).PostAsync($"/api/v1/organizations/{org.Id}/orders/draft", null)));
        var ids = new HashSet<Guid>();
        foreach (var r in responses)
        {
            Assert.True(r.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, $"Unexpected {r.StatusCode}");
            ids.Add((await r.Content.ReadFromJsonAsync<OrderDto>(Json))!.Id);
        }

        Assert.Single(ids);
        Assert.Equal(1, await _factory.WithDbAsync(db => db.Orders.CountAsync(o => o.OrganizationId == org.Id && o.Status == OrderStatus.Draft)));
    }
}
