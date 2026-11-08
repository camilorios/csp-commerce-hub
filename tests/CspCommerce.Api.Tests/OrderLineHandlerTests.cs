using System.Net;
using System.Net.Http.Json;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Marketplace;
using CspCommerce.Api.PartnerCenter;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.Tests;

/// <summary>
/// Diagnóstico BE-08: the cart use cases run without HTTP, and the endpoints map their outcome to the same responses as
/// before the extraction (the HTTP behavior is still covered by MarketplaceApiTests, PerUserDraftTests, etc.).
/// </summary>
public sealed class OrderLineHandlerTests : IDisposable
{
    private readonly ApiFactory _factory = new();
    private readonly TestUser _member = TestUser.Customer();

    public void Dispose() => _factory.Dispose();

    private sealed record Caller(Guid? ObjectId) : ICurrentUser
    {
        public bool IsPartnerStaff => false;
        public Guid? TenantId => Guid.Parse(TestUser.HomeTenantId);
        public bool IsHomeTenant => true;
        public string? CorrelationId => null;
    }

    private async Task<(Organization Org, CatalogItem Item, Order Draft)> SeedAsync()
    {
        var org = await _factory.SeedOrganizationAsync("Handlers " + Guid.NewGuid(), (_member.ObjectId, OrganizationRole.CustomerAdmin));
        var item = await _factory.WithDbAsync(async db =>
        {
            var i = new CatalogItem
            {
                Sku = "BB-" + Guid.NewGuid().ToString("N")[..6],
                Name = "Business Basic",
                Category = new ProductCategory { Name = "M365", Slug = "m365-" + Guid.NewGuid().ToString("N")[..6] },
                CostUsd = 6m,
                DefaultMarginPercent = 20m,
                IsPublished = true,
                MinQuantity = 1,
                MaxQuantity = 10,
            };
            db.CatalogItems.Add(i);
            await db.SaveChangesAsync();
            return i;
        });
        var created = await _factory.CreateClientAs(_member).PostAsync($"/api/v1/organizations/{org.Id}/orders/draft", null);
        var draft = (await created.Content.ReadFromJsonAsync<OrderDto>(HttpClientJson.Options))!;
        var order = await _factory.WithDbAsync(db => db.Orders.SingleAsync(o => o.Id == draft.Id));
        return (org, item, order);
    }

    private async Task<OrderUseCaseResult> AddAsync(Guid caller, Guid orgId, Guid orderId, AddOrderLineRequest request)
    {
        using var scope = _factory.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var user = new Caller(caller);
        await using var db = new AppDbContext(sp.GetRequiredService<DbContextOptions<AppDbContext>>(), user, TimeProvider.System);
        var handler = new AddOrderLineHandler(db, user, new PricingService(db, TimeProvider.System, sp.GetRequiredService<IOptions<MarketplaceOptions>>()),
            TimeProvider.System, sp.GetRequiredService<IPartnerCenterClient>(), sp.GetRequiredService<IOptions<PartnerCenterOptions>>());
        return await handler.HandleAsync(orgId, orderId, request, "trace-1", CancellationToken.None);
    }

    [Fact]
    public async Task AddOrderLineHandler_RunsTheCartRules_WithoutHttp()
    {
        var (org, item, draft) = await SeedAsync();

        var tooMany = await AddAsync(_member.ObjectId, org.Id, draft.Id, new AddOrderLineRequest(item.Id, 11, null, null));
        var neither = await AddAsync(_member.ObjectId, org.Id, draft.Id, new AddOrderLineRequest(null, null, null, null));
        var stranger = await AddAsync(Guid.NewGuid(), org.Id, draft.Id, new AddOrderLineRequest(item.Id, 1, null, null));
        var added = await AddAsync(_member.ObjectId, org.Id, draft.Id, new AddOrderLineRequest(item.Id, 3, null, null));

        Assert.Equal((OrderUseCaseOutcome.Invalid, "quantity"), (tooMany.Outcome, tooMany.Field));
        Assert.Equal((OrderUseCaseOutcome.Invalid, "line"), (neither.Outcome, neither.Field));
        Assert.Same(OrderUseCaseResult.NotFound, stranger);
        Assert.Equal(OrderUseCaseOutcome.Ok, added.Outcome);
        var line = Assert.Single(added.Order!.Lines);
        Assert.Equal((3, 7.20m, 21.60m), (line.Quantity, line.UnitPriceUsd, line.LineTotalUsd));
        Assert.Equal(21.60m, added.Order.TotalUsd);
    }

    [Fact]
    public async Task EndpointsMapOutcomes_ToTheSameResponsesAsBefore()
    {
        var (org, item, draft) = await SeedAsync();
        var client = _factory.CreateClientAs(_member);
        var lines = $"/api/v1/organizations/{org.Id}/orders/{draft.Id}/lines";

        var invalid = await client.PostAsJsonAsync(lines, new AddOrderLineRequest(item.Id, 0, null, null), HttpClientJson.Options);
        var ok = await client.PostAsJsonAsync(lines, new AddOrderLineRequest(item.Id, 2, null, null), HttpClientJson.Options);
        var lineId = (await ok.Content.ReadFromJsonAsync<OrderDto>(HttpClientJson.Options))!.Lines.Single().Id;
        var patched = await client.PatchAsJsonAsync($"{lines}/{lineId}", new UpdateOrderLineRequest(5), HttpClientJson.Options);
        var removed = await client.DeleteAsync($"{lines}/{lineId}");
        var missing = await client.DeleteAsync($"{lines}/{lineId}");

        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Contains("\"quantity\"", await invalid.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(5, (await patched.Content.ReadFromJsonAsync<OrderDto>(HttpClientJson.Options))!.Lines.Single().Quantity);
        Assert.Empty((await removed.Content.ReadFromJsonAsync<OrderDto>(HttpClientJson.Options))!.Lines);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        var conflict = OrderEndpoints.ToResult(OrderUseCaseResult.Conflict("Only draft orders can be edited."));
        var problem = Assert.IsType<ProblemHttpResult>(conflict);
        Assert.Equal((409, "Only draft orders can be edited."), (problem.StatusCode, problem.ProblemDetails.Title));
        var invalidResult = Assert.IsType<ProblemHttpResult>(OrderEndpoints.ToResult(OrderUseCaseResult.Invalid("quantity", "x")));
        Assert.Equal(["x"], Assert.IsType<Microsoft.AspNetCore.Http.HttpValidationProblemDetails>(invalidResult.ProblemDetails).Errors["quantity"]);
        Assert.IsType<NotFound>(OrderEndpoints.ToResult(OrderUseCaseResult.NotFound));
    }
}
