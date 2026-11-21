using System.Net;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Marketplace;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Tests;

/// <summary>
/// PROV-RETRY-01: the organization's customer admin may retry a live provisioning that failed, from the self-service portal.
/// Dry runs, the first manual provisioning and anything in another organization stay forbidden. Runs on SQLite locally and
/// on PostgreSQL (real migrations, RLS) in the api-postgres CI job; Partner Center is the in-memory simulator.
/// </summary>
public sealed partial class ProvisioningTests
{
    /// <summary>An approved order whose first live checkout failed (ProvisioningFailed), started by the platform admin.</summary>
    private async Task<OrderDto> FailedOrderAsync(Seeded seed)
    {
        var order = await ApprovedOrderAsync(seed.OrgId, new AddOrderLineRequest(seed.ItemId, 1, null, null));
        _factory.PartnerCenter.CheckoutOrderError = "Temporary checkout failure";
        Assert.Equal(HttpStatusCode.Accepted, (await ProvisionAsync(order, dryRun: false)).StatusCode);
        Assert.Equal(ProvisioningStatus.Failed, (await WaitForOperationsAsync(order, 1)).Single().Status);
        var failed = await ReloadAsync(order);
        Assert.Equal(OrderStatus.ProvisioningFailed, failed.Status);
        return failed;
    }

    [Fact]
    public async Task CustomerAdmin_RetriesOwnFailedOrder_ReusingTheSameCart_AndIsRecordedAsTheActor()
    {
        Create("Live");
        var seed = await SeedAsync();
        var order = await FailedOrderAsync(seed);
        _factory.PartnerCenter.CheckoutOrderError = null;

        Assert.Equal(HttpStatusCode.BadRequest, (await ProvisionAsync(order, dryRun: false, confirm: "ORD-WRONG", as_: _customerAdmin)).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await ProvisionAsync(order, dryRun: false, as_: _customerAdmin)).StatusCode);
        var ops = await WaitForOperationsAsync(order, 2);

        var retry = ops.OrderBy(o => o.CreatedAt).Last();
        Assert.Equal(ProvisioningStatus.Succeeded, retry.Status);
        Assert.Equal(OrderStatus.Provisioned, (await ReloadAsync(order)).Status);
        // Same cart, checked out again: no second purchase.
        Assert.Single(_factory.PartnerCenter.Writes, w => w.PathAndQuery.EndsWith("/carts"));
        Assert.Equal(2, _factory.PartnerCenter.CheckoutCounts.Values.Single());

        var (requestedBy, trigger, audited) = await _factory.WithDbAsync(async db =>
        {
            var op = await db.ProvisioningOperations.SingleAsync(p => p.Id == retry.Id);
            var audit = await db.AuditEntries.AnyAsync(a => a.EntityType == nameof(ProvisioningOperation) && a.EntityId == retry.Id
                && a.Action == "Created" && a.ActorObjectId == _customerAdmin.ObjectId);
            return (op.RequestedBy, op.Trigger, audit);
        });
        Assert.Equal(_customerAdmin.ObjectId, requestedBy);
        Assert.Equal(ProvisioningTrigger.SelfService, trigger);
        Assert.True(audited);
    }

    [Fact]
    public async Task CustomerAdmin_OfAnotherOrganization_CustomerUser_AndOperator_CannotRetry()
    {
        Create("Live");
        var seed = await SeedAsync();
        var order = await FailedOrderAsync(seed);
        _factory.PartnerCenter.CheckoutOrderError = null;
        var otherAdmin = TestUser.Customer();
        await _factory.SeedOrganizationAsync("Other " + Guid.NewGuid(), (otherAdmin.ObjectId, OrganizationRole.CustomerAdmin));
        var customerUser = TestUser.Customer();
        await _factory.WithDbAsync(async db =>
        {
            db.OrganizationMemberships.Add(new OrganizationMembership
            {
                OrganizationId = seed.OrgId,
                UserObjectId = customerUser.ObjectId,
                Role = OrganizationRole.CustomerUser,
            });
            await db.SaveChangesAsync();
            return 0;
        });

        Assert.Equal(HttpStatusCode.Forbidden, (await ProvisionAsync(order, dryRun: false, as_: otherAdmin)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ProvisionAsync(order, dryRun: false, as_: customerUser)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ProvisionAsync(order, dryRun: false, as_: _operator)).StatusCode);
        Assert.Equal(OrderStatus.ProvisioningFailed, (await ReloadAsync(order)).Status);
        Assert.Single(_factory.PartnerCenter.Writes, w => w.PathAndQuery.EndsWith("/carts"));
        Assert.Equal(1, _factory.PartnerCenter.CheckoutCounts.Values.Single());
    }

    [Fact]
    public async Task CustomerAdmin_CannotDryRun_NorStartTheFirstProvisioning()
    {
        Create("Live");
        var seed = await SeedAsync();
        var order = await ApprovedOrderAsync(seed.OrgId, new AddOrderLineRequest(seed.ItemId, 1, null, null));

        Assert.Equal(HttpStatusCode.Forbidden, (await ProvisionAsync(order, dryRun: true, as_: _customerAdmin)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ProvisionAsync(order, dryRun: false, as_: _customerAdmin)).StatusCode);
        Assert.Equal(OrderStatus.Approved, (await ReloadAsync(order)).Status);
        Assert.Empty(_factory.PartnerCenter.Writes);
    }

    [Fact]
    public async Task CustomerAdmin_RetryOfAnOrderThatDidNotFail_Is409()
    {
        Create("Live");
        var seed = await SeedAsync();
        var order = await ApprovedOrderAsync(seed.OrgId, new AddOrderLineRequest(seed.ItemId, 1, null, null));
        Assert.Equal(HttpStatusCode.Accepted, (await ProvisionAsync(order, dryRun: false)).StatusCode);
        await WaitForOperationsAsync(order, 1);
        order = await ReloadAsync(order);
        Assert.Equal(OrderStatus.Provisioned, order.Status);

        var again = await ProvisionAsync(order, dryRun: false, as_: _customerAdmin);

        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Contains("invalid-order-status", await again.Content.ReadAsStringAsync());
        Assert.Equal(1, _factory.PartnerCenter.CheckoutCounts.Values.Single());
    }
}
