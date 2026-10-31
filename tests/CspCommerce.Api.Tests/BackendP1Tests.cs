using System.Net;
using System.Net.Http.Json;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Marketplace;
using CspCommerce.Api.Organizations;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using CspCommerce.Api.Tests.Infrastructure;

namespace CspCommerce.Api.Tests;

/// <summary>Diagnóstico BE-02, BE-04, BE-05, BE-06 and BE-12.</summary>
public sealed class BackendP1Tests : IDisposable
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;
    private readonly ApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public void BE02_SearchPattern_EscapesLikeWildcards()
    {
        Assert.Equal("%E5%", Search.ContainsPattern(" E5 "));
        Assert.Equal("%100\\%\\_off\\\\%", Search.ContainsPattern("100%_off\\"));
    }

    [Fact]
    public async Task BE02_OrganizationSearch_IsCaseInsensitive_AndTreatsWildcardsLiterally()
    {
        await _factory.SeedOrganizationAsync("Contoso Guatemala");
        await _factory.SeedOrganizationAsync("Fabrikam");
        var op = _factory.CreateClientAs(TestUser.Operator());

        var found = await op.GetFromJsonAsync<PagedResult<OrganizationDto>>("/api/v1/organizations?search=CONTOSO", Json);
        var wildcard = await op.GetFromJsonAsync<PagedResult<OrganizationDto>>("/api/v1/organizations?search=%25", Json);

        Assert.Equal(["Contoso Guatemala"], found!.Items.Select(o => o.Name));
        Assert.Empty(wildcard!.Items);
    }

    [Fact]
    public void BE04_TenantDirectory_ReadsAnImmutableSnapshot()
    {
        var directory = new CustomerTenantDirectory();
        var tenant = Guid.NewGuid();

        Assert.False(directory.IsCustomerTenant(tenant));
        directory.Replace([tenant]);
        Assert.True(directory.IsCustomerTenant(tenant));
    }

    [Fact]
    public async Task BE05_PartnerQueue_IsPaginatedByCursor_AndFilterableByOrganization()
    {
        var customer = TestUser.Customer();
        var org = await _factory.SeedOrganizationAsync("Cola " + Guid.NewGuid(), (customer.ObjectId, OrganizationRole.CustomerAdmin));
        var other = await _factory.SeedOrganizationAsync("Otra " + Guid.NewGuid());
        await _factory.WithDbAsync(async db =>
        {
            for (var i = 0; i < 5; i++)
            {
                db.Orders.Add(new Order { OrganizationId = org.Id, Number = $"ORD-20261030-{i:X8}", Status = OrderStatus.PendingPartnerReview });
            }
            db.Orders.Add(new Order { OrganizationId = other.Id, Number = "ORD-20261030-FFFFFFFF", Status = OrderStatus.PendingPartnerReview });
            return await db.SaveChangesAsync();
        });
        var op = _factory.CreateClientAs(TestUser.Operator());

        var first = await op.GetFromJsonAsync<OrderPage>($"/api/v1/orders?organizationId={org.Id}&pageSize=2", Json);
        var second = await op.GetFromJsonAsync<OrderPage>($"/api/v1/orders?organizationId={org.Id}&pageSize=2&cursor={first!.NextCursor}", Json);
        var last = await op.GetFromJsonAsync<OrderPage>($"/api/v1/orders?organizationId={org.Id}&pageSize=2&cursor={second!.NextCursor}", Json);

        Assert.Equal(["ORD-20261030-00000000", "ORD-20261030-00000001"], first.Items.Select(o => o.Number));
        Assert.Equal(["ORD-20261030-00000002", "ORD-20261030-00000003"], second.Items.Select(o => o.Number));
        Assert.Equal(["ORD-20261030-00000004"], last!.Items.Select(o => o.Number));
        Assert.Null(last.NextCursor);
    }

    [Fact]
    public async Task BE06_SampleCatalogEndpoint_IsGone()
    {
        var response = await _factory.CreateClientAs(TestUser.Operator()).GetAsync("/api/v1/catalog");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public void BE12_RejectionReason_NeedsAtLeastTenCharacters()
    {
        var order = new Order { Number = "ORD-1", Status = OrderStatus.PendingCustomerApproval };
        Assert.Throws<OrderWorkflowException>(() => order.Reject(Guid.NewGuid(), false, "No.", DateTimeOffset.UtcNow));
        order.Reject(Guid.NewGuid(), false, "Sin presupuesto este mes", DateTimeOffset.UtcNow);
        Assert.Equal(OrderStatus.Rejected, order.Status);
    }

    [Fact]
    public void UX02_ProductKey_GroupsVariantsOfOneSku_WithoutRevealingPartnerCenterIds()
    {
        CatalogItem Variant(string term, string cycle) => new()
        {
            Sku = term + cycle,
            Name = "E3",
            TermDuration = term,
            BillingCycle = cycle,
            PartnerCenterProductId = "CFQ7TTC0LFLX",
            PartnerCenterSkuId = "0001",
        };
        var monthly = CatalogEndpoints.ProductKey(Variant("P1M", "monthly"));
        var annual = CatalogEndpoints.ProductKey(Variant("P1Y", "annual"));
        var other = CatalogEndpoints.ProductKey(new CatalogItem { Sku = "x", Name = "x", PartnerCenterProductId = "CFQ7TTC0LFLX", PartnerCenterSkuId = "0002" });

        Assert.Equal(monthly, annual);
        Assert.NotEqual(monthly, other);
        Assert.DoesNotContain("CFQ7", monthly, StringComparison.OrdinalIgnoreCase);
    }
}
