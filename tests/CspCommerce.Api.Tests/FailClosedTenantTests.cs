using System.Net;
using CspCommerce.Api.Security;
using CspCommerce.Api.Tests.Infrastructure;

namespace CspCommerce.Api.Tests;

/// <summary>Diagnóstico P0-05: a caller without a tid claim is never treated as the partner's own tenant.</summary>
public sealed class FailClosedTenantTests : IDisposable
{
    private readonly ApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task PlatformAdminRole_WithoutTid_IsForbiddenOnPartnerEndpoints()
    {
        var withoutTid = _factory.CreateClientAs(new TestUser(Guid.NewGuid(), PartnerRoles.PlatformAdmin));
        withoutTid.DefaultRequestHeaders.Add(TestAuthHandler.NoTenantHeader, "1");
        var withTid = _factory.CreateClientAs(TestUser.Admin());

        Assert.Equal(HttpStatusCode.Forbidden, (await withoutTid.GetAsync("/api/v1/marketplace/admin/items")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await withoutTid.GetAsync("/api/v1/quote-requests")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await withTid.GetAsync("/api/v1/marketplace/admin/items")).StatusCode);
    }
}
