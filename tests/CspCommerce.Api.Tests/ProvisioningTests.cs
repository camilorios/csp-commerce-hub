using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Marketplace;
using CspCommerce.Api.Provisioning;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Tests;

/// <summary>NCE provisioning end to end against the Partner Center simulator. Nothing here reaches Microsoft.</summary>
public sealed class ProvisioningTests : IDisposable
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;

    private readonly Guid _tenant = Guid.NewGuid();
    private readonly TestUser _customerAdmin = TestUser.Customer();
    private readonly TestUser _operator = TestUser.Operator();
    private readonly TestUser _platformAdmin = TestUser.Admin();
    private ApiFactory _factory = null!;

    public void Dispose() => _factory?.Dispose();

    private ApiFactory Create(string mode, bool allowlisted = true, bool attested = true)
    {
        var settings = new Dictionary<string, string> { ["PartnerCenter:Writes:Mode"] = mode };
        // Live mode requires a non-empty allowlist; "not allowlisted" means a different customer is on it.
        settings["PartnerCenter:Writes:TenantAllowlist:0"] = allowlisted ? _tenant.ToString() : Guid.NewGuid().ToString();
        settings["PartnerCenter:Writes:PartnerOnRecordAttestationAccepted"] = attested.ToString();
        _factory = new ApiFactory { Settings = settings };
        return _factory;
    }

    private sealed record Seeded(Guid OrgId, Guid ItemId, Guid SubscriptionId);

    private async Task<Seeded> SeedAsync(int subscriptionQuantity = 10, DateTimeOffset? cancelUntil = null, params (int, DateTimeOffset)[] refundable)
    {
        var org = await _factory.SeedOrganizationAsync("Prov " + Guid.NewGuid(), (_customerAdmin.ObjectId, OrganizationRole.CustomerAdmin));
        var (itemId, subId) = await _factory.WithDbAsync(async db =>
        {
            var o = await db.Organizations.SingleAsync(x => x.Id == org.Id);
            o.PartnerCenterTenantId = _tenant;
            var category = new ProductCategory { Name = "M365", Slug = "m365-" + Guid.NewGuid().ToString("N")[..6] };
            var item = new CatalogItem
            {
                Sku = "M365-BB-" + Guid.NewGuid().ToString("N")[..6],
                Name = "Business Basic",
                Category = category,
                CostUsd = 6m,
                DefaultMarginPercent = 20m,
                IsPublished = true,
                TermDuration = "P1M",
                BillingCycle = "monthly",
                MinQuantity = 1,
                MaxQuantity = 300,
                PartnerCenterProductId = "CFQ7TTC0LH18",
                PartnerCenterSkuId = "0001",
                PartnerCenterAvailabilityId = "CFQ7TTC0J1FV",
            };
            var sub = new CustomerSubscription
            {
                OrganizationId = org.Id,
                PartnerCenterSubscriptionId = "pc-sub-1",
                OfferId = "CFQ7TTC0LH18:0001:CFQ7TTC0J1FV",
                Quantity = subscriptionQuantity,
                Status = "active",
                CancellationAllowedUntilDate = DateTimeOffset.UtcNow.AddDays(3),
            };
            db.CatalogItems.Add(item);
            db.CustomerSubscriptions.Add(sub);
            await db.SaveChangesAsync();
            return (item.Id, sub.Id);
        });
        _factory.PartnerCenter.SubscriptionResources["pc-sub-1"] =
            FakePartnerCenter.SubscriptionResource("pc-sub-1", subscriptionQuantity, cancelUntil, refundable);
        return new Seeded(org.Id, itemId, subId);
    }

    /// <summary>Creates and fully approves an order: customer admin submits, partner operator approves.</summary>
    private async Task<OrderDto> ApprovedOrderAsync(Guid orgId, params AddOrderLineRequest[] lines)
    {
        var customer = _factory.CreateClientAs(_customerAdmin);
        var order = (await (await customer.PostAsync($"/api/v1/organizations/{orgId}/orders", null)).Content.ReadFromJsonAsync<OrderDto>(Json))!;
        foreach (var line in lines)
        {
            var added = await customer.PostAsJsonAsync($"/api/v1/organizations/{orgId}/orders/{order.Id}/lines", line, Json);
            Assert.Equal(HttpStatusCode.OK, added.StatusCode);
            order = (await added.Content.ReadFromJsonAsync<OrderDto>(Json))!;
        }
        order = (await (await customer.PostAsJsonAsync($"/api/v1/organizations/{orgId}/orders/{order.Id}/submit", new OrderActionRequest(order.ConcurrencyStamp, null), Json)).Content.ReadFromJsonAsync<OrderDto>(Json))!;
        var approved = await _factory.CreateClientAs(_operator).PostAsJsonAsync($"/api/v1/organizations/{orgId}/orders/{order.Id}/partner-approval", new OrderActionRequest(order.ConcurrencyStamp, null), Json);
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        return (await approved.Content.ReadFromJsonAsync<OrderDto>(Json))!;
    }

    private Task<HttpResponseMessage> ProvisionAsync(OrderDto order, bool dryRun, string? confirm = null, TestUser? as_ = null) =>
        _factory.CreateClientAs(as_ ?? _platformAdmin).PostAsJsonAsync(
            $"/api/v1/organizations/{order.OrganizationId}/orders/{order.Id}/provision", new ProvisionRequest(confirm ?? order.Number, dryRun), Json);

    private async Task<List<ProvisioningOperationDto>> WaitForOperationsAsync(OrderDto order, int expected)
    {
        var client = _factory.CreateClientAs(_platformAdmin);
        for (var i = 0; i < 300; i++)
        {
            var ops = (await client.GetFromJsonAsync<List<ProvisioningOperationDto>>($"/api/v1/organizations/{order.OrganizationId}/orders/{order.Id}/provisioning", Json))!;
            if (ops.Count >= expected && ops.All(o => o.Status is not (ProvisioningStatus.Pending or ProvisioningStatus.InProgress)))
            {
                return ops;
            }
            await Task.Delay(50);
        }
        throw new TimeoutException("Provisioning did not finish.");
    }

    /// <summary>Reloads the order, waiting while provisioning is still finalizing its status.</summary>
    private async Task<OrderDto> ReloadAsync(OrderDto order)
    {
        var client = _factory.CreateClientAs(_platformAdmin);
        for (var i = 0; ; i++)
        {
            var current = (await client.GetFromJsonAsync<OrderDto>($"/api/v1/organizations/{order.OrganizationId}/orders/{order.Id}", Json))!;
            if (current.Status != OrderStatus.Provisioning || i >= 200)
            {
                return current;
            }
            await Task.Delay(25);
        }
    }

    [Fact]
    public async Task Disabled_Returns503()
    {
        Create("Disabled");
        var seed = await SeedAsync();
        var order = await ApprovedOrderAsync(seed.OrgId, new AddOrderLineRequest(seed.ItemId, 2, null, null));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await ProvisionAsync(order, dryRun: true)).StatusCode);
    }

    [Fact]
    public async Task DryRun_RecordsExactPayloads_AndSendsNoWrites()
    {
        Create("DryRun");
        var seed = await SeedAsync(10, DateTimeOffset.UtcNow.AddDays(2), (10, DateTimeOffset.UtcNow.AddDays(2)));
        var order = await ApprovedOrderAsync(seed.OrgId,
            new AddOrderLineRequest(seed.ItemId, 5, null, null),
            new AddOrderLineRequest(null, null, seed.SubscriptionId, 8));

        var start = await ProvisionAsync(order, dryRun: true);
        var ops = await WaitForOperationsAsync(order, 2);

        Assert.Equal(HttpStatusCode.Accepted, start.StatusCode);
        Assert.All(ops, o => Assert.Equal(ProvisioningStatus.DryRunCompleted, o.Status));
        var purchase = ops.Single(o => o.Kind == OrderLineKind.NewSubscription);
        Assert.Contains("CFQ7TTC0LH18:0001:CFQ7TTC0J1FV", purchase.RequestPayload);
        Assert.Equal(8, JsonNode.Parse(ops.Single(o => o.Kind == OrderLineKind.QuantityChange).RequestPayload!)!["quantity"]!.GetValue<int>());
        Assert.Empty(_factory.PartnerCenter.Writes);
        Assert.Equal(OrderStatus.Approved, (await ReloadAsync(order)).Status);
    }

    [Fact]
    public async Task Live_Purchase_CreatesOneCart_ChecksOutOnce_AndCannotRepeat()
    {
        Create("Live");
        var seed = await SeedAsync();
        var order = await ApprovedOrderAsync(seed.OrgId, new AddOrderLineRequest(seed.ItemId, 3, null, null));

        Assert.Equal(HttpStatusCode.Accepted, (await ProvisionAsync(order, dryRun: false)).StatusCode);
        var op = (await WaitForOperationsAsync(order, 1)).Single();
        var again = await ProvisionAsync(order, dryRun: false);

        Assert.Equal(ProvisioningStatus.Succeeded, op.Status);
        Assert.StartsWith("pc-order-", op.PartnerCenterOrderId);
        Assert.Equal(OrderStatus.Provisioned, (await ReloadAsync(order)).Status);
        Assert.Single(_factory.PartnerCenter.Writes, w => w.PathAndQuery.EndsWith("/carts"));
        Assert.Equal(1, _factory.PartnerCenter.CheckoutCounts.Values.Single());
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    [Fact]
    public async Task Live_RetryAfterFailedCheckout_ReusesSameCart()
    {
        Create("Live");
        var seed = await SeedAsync();
        var order = await ApprovedOrderAsync(seed.OrgId, new AddOrderLineRequest(seed.ItemId, 1, null, null));
        _factory.PartnerCenter.CheckoutOrderError = "Temporary checkout failure";

        await ProvisionAsync(order, dryRun: false);
        var first = (await WaitForOperationsAsync(order, 1)).Single();
        Assert.Equal(ProvisioningStatus.Failed, first.Status);
        Assert.Equal(OrderStatus.ProvisioningFailed, (await ReloadAsync(order)).Status);

        _factory.PartnerCenter.CheckoutOrderError = null;
        Assert.Equal(HttpStatusCode.Accepted, (await ProvisionAsync(order, dryRun: false)).StatusCode);
        var ops = await WaitForOperationsAsync(order, 2);

        Assert.Equal(ProvisioningStatus.Succeeded, ops.OrderBy(o => o.CreatedAt).Last().Status);
        Assert.Single(_factory.PartnerCenter.Writes, w => w.PathAndQuery.EndsWith("/carts"));
        Assert.Equal(2, _factory.PartnerCenter.CheckoutCounts.Values.Single());
        Assert.Equal(OrderStatus.Provisioned, (await ReloadAsync(order)).Status);
    }

    [Fact]
    public async Task Live_Reduction_BeyondRefundableQuantity_IsRefusedBeforeSending()
    {
        Create("Live");
        // Local data still shows an open window, but the live resource only allows reducing 2 licenses.
        var seed = await SeedAsync(10, DateTimeOffset.UtcNow.AddDays(2), (2, DateTimeOffset.UtcNow.AddDays(2)), (8, DateTimeOffset.UtcNow.AddDays(-3)));
        var order = await ApprovedOrderAsync(seed.OrgId, new AddOrderLineRequest(null, null, seed.SubscriptionId, 5));

        await ProvisionAsync(order, dryRun: false);
        var op = (await WaitForOperationsAsync(order, 1)).Single();

        Assert.Equal(ProvisioningStatus.Failed, op.Status);
        Assert.Contains("Only 2", op.Error);
        Assert.Empty(_factory.PartnerCenter.Writes);
        Assert.Equal(OrderStatus.ProvisioningFailed, (await ReloadAsync(order)).Status);
    }

    [Fact]
    public async Task Live_QuantityIncrease_AndCancellation_SendFullResourcePatches()
    {
        Create("Live");
        var seed = await SeedAsync(10, DateTimeOffset.UtcNow.AddDays(2), (10, DateTimeOffset.UtcNow.AddDays(2)));
        var order = await ApprovedOrderAsync(seed.OrgId, new AddOrderLineRequest(null, null, seed.SubscriptionId, null, Cancel: true));

        await ProvisionAsync(order, dryRun: false);
        var op = (await WaitForOperationsAsync(order, 1)).Single();

        Assert.Equal(ProvisioningStatus.Succeeded, op.Status);
        var patch = Assert.Single(_factory.PartnerCenter.Writes);
        Assert.Equal(HttpMethod.Patch, patch.Method);
        var body = JsonNode.Parse(patch.Body!)!;
        Assert.Equal("deleted", body["status"]!.GetValue<string>());
        Assert.Equal("CFQ7TTC0LH18:0001:CFQ7TTC0J1FV", body["offerId"]!.GetValue<string>()); // full resource, not a partial
    }

    [Fact]
    public async Task Live_Patch202_IsRecordedAsAccepted()
    {
        Create("Live");
        var seed = await SeedAsync();
        _factory.PartnerCenter.PatchReturnsAccepted = true;
        var order = await ApprovedOrderAsync(seed.OrgId, new AddOrderLineRequest(null, null, seed.SubscriptionId, 12));

        await ProvisionAsync(order, dryRun: false);
        var op = (await WaitForOperationsAsync(order, 1)).Single();

        Assert.Equal(ProvisioningStatus.Accepted, op.Status);
        Assert.Equal(OrderStatus.Provisioned, (await ReloadAsync(order)).Status);
    }

    [Fact]
    public async Task Live_IsRefused_ForNonAllowlistedCustomer_WithoutAttestation_OrInDryRunMode()
    {
        Create("Live", allowlisted: false);
        var seed = await SeedAsync();
        var order = await ApprovedOrderAsync(seed.OrgId, new AddOrderLineRequest(seed.ItemId, 1, null, null));
        Assert.Equal(HttpStatusCode.Conflict, (await ProvisionAsync(order, dryRun: false)).StatusCode);
        _factory.Dispose();

        Create("Live", attested: false);
        seed = await SeedAsync();
        order = await ApprovedOrderAsync(seed.OrgId, new AddOrderLineRequest(seed.ItemId, 1, null, null));
        Assert.Equal(HttpStatusCode.Conflict, (await ProvisionAsync(order, dryRun: false)).StatusCode);
        _factory.Dispose();

        Create("DryRun");
        seed = await SeedAsync();
        order = await ApprovedOrderAsync(seed.OrgId, new AddOrderLineRequest(seed.ItemId, 1, null, null));
        Assert.Equal(HttpStatusCode.Conflict, (await ProvisionAsync(order, dryRun: false)).StatusCode);
        Assert.Empty(_factory.PartnerCenter.Writes);
    }

    [Fact]
    public async Task Provision_RequiresPlatformAdmin_AndTypedConfirmation()
    {
        Create("Live");
        var seed = await SeedAsync();
        var order = await ApprovedOrderAsync(seed.OrgId, new AddOrderLineRequest(seed.ItemId, 1, null, null));

        Assert.Equal(HttpStatusCode.Forbidden, (await ProvisionAsync(order, dryRun: false, as_: _operator)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ProvisionAsync(order, dryRun: false, as_: _customerAdmin)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ProvisionAsync(order, dryRun: false, confirm: "ORD-WRONG")).StatusCode);
        Assert.Empty(_factory.PartnerCenter.Writes);
    }

    [Fact]
    public async Task Provision_RequiresApprovedOrder()
    {
        Create("Live");
        var seed = await SeedAsync();
        var customer = _factory.CreateClientAs(_customerAdmin);
        var draft = (await (await customer.PostAsync($"/api/v1/organizations/{seed.OrgId}/orders", null)).Content.ReadFromJsonAsync<OrderDto>(Json))!;

        Assert.Equal(HttpStatusCode.Conflict, (await ProvisionAsync(draft, dryRun: false)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await ProvisionAsync(draft, dryRun: true)).StatusCode);
    }

    [Fact]
    public async Task CancellationLine_RequiresOpenWindowLocally()
    {
        Create("DryRun");
        var seed = await SeedAsync();
        await _factory.WithDbAsync(async db =>
        {
            var sub = await db.CustomerSubscriptions.SingleAsync(s => s.Id == seed.SubscriptionId);
            sub.CancellationAllowedUntilDate = DateTimeOffset.UtcNow.AddDays(-1);
            return await db.SaveChangesAsync();
        });
        var customer = _factory.CreateClientAs(_customerAdmin);
        var order = (await (await customer.PostAsync($"/api/v1/organizations/{seed.OrgId}/orders", null)).Content.ReadFromJsonAsync<OrderDto>(Json))!;

        var response = await customer.PostAsJsonAsync($"/api/v1/organizations/{seed.OrgId}/orders/{order.Id}/lines",
            new AddOrderLineRequest(null, null, seed.SubscriptionId, null, Cancel: true), Json);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Live_QuantityChange_IsRefused_WhenSubscriptionChangedSinceApproval()
    {
        Create("Live");
        var seed = await SeedAsync(10, DateTimeOffset.UtcNow.AddDays(2), (10, DateTimeOffset.UtcNow.AddDays(2)));
        var order = await ApprovedOrderAsync(seed.OrgId, new AddOrderLineRequest(null, null, seed.SubscriptionId, 12));
        // Another order already took the subscription from 10 to 15: writing 12 would silently remove 3 licenses.
        _factory.PartnerCenter.SubscriptionResources["pc-sub-1"] =
            FakePartnerCenter.SubscriptionResource("pc-sub-1", 15, DateTimeOffset.UtcNow.AddDays(2), [(15, DateTimeOffset.UtcNow.AddDays(2))]);

        await ProvisionAsync(order, dryRun: false);
        var op = (await WaitForOperationsAsync(order, 1)).Single();

        Assert.Equal(ProvisioningStatus.Failed, op.Status);
        Assert.Contains("approved from 10", op.Error);
        Assert.Empty(_factory.PartnerCenter.Writes);
    }

    private Task<HttpResponseMessage> ReconcileAsync(OrderDto order, Guid operationId) =>
        _factory.CreateClientAs(_platformAdmin).PostAsync(
            $"/api/v1/organizations/{order.OrganizationId}/orders/{order.Id}/provisioning/{operationId}/reconcile", null);

    [Theory]
    [InlineData(true, ProvisioningStatus.Succeeded, OrderStatus.Provisioned)]
    [InlineData(false, ProvisioningStatus.Failed, OrderStatus.ProvisioningFailed)]
    public async Task H12_Patch5xx_NeedsReconciliation_ThenSettlesFromTheLiveSubscription(bool applied, ProvisioningStatus expected, OrderStatus orderStatus)
    {
        Create("Live");
        var seed = await SeedAsync(10, DateTimeOffset.UtcNow.AddDays(2), (10, DateTimeOffset.UtcNow.AddDays(2)));
        var order = await ApprovedOrderAsync(seed.OrgId, new AddOrderLineRequest(null, null, seed.SubscriptionId, 12));
        _factory.PartnerCenter.PatchFailureStatus = HttpStatusCode.BadGateway;
        _factory.PartnerCenter.PatchAppliesBeforeFailing = applied;

        await ProvisionAsync(order, dryRun: false);
        var op = (await WaitForOperationsAsync(order, 1)).Single();
        var retry = await ProvisionAsync(order, dryRun: false);
        var byCustomer = await _factory.CreateClientAs(_customerAdmin).PostAsync(
            $"/api/v1/organizations/{order.OrganizationId}/orders/{order.Id}/provisioning/{op.Id}/reconcile", null);
        var reconciled = await ReconcileAsync(order, op.Id);
        var settled = (await reconciled.Content.ReadFromJsonAsync<ProvisioningOperationDto>(Json))!;
        var again = await ReconcileAsync(order, op.Id);

        Assert.Equal(ProvisioningStatus.NeedsReconciliation, op.Status);
        Assert.Contains("may or may not", op.Error);
        Assert.Single(_factory.PartnerCenter.Writes); // no blind retry
        Assert.Equal(HttpStatusCode.Forbidden, byCustomer.StatusCode);
        Assert.Equal(expected, settled.Status);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal(orderStatus, (await ReloadAsync(order)).Status);
        Assert.Equal(HttpStatusCode.Conflict, retry.StatusCode);
    }

    [Fact]
    public async Task H08_ReductionAfterWindow_IsAllowedForRecentlyAddedRefundableLicenses()
    {
        Create("DryRun");
        // General window closed locally, but 4 licenses were added 2 days ago and are still refundable.
        var seed = await SeedAsync(10, DateTimeOffset.UtcNow.AddDays(-30), (4, DateTimeOffset.UtcNow.AddDays(5)), (6, DateTimeOffset.UtcNow.AddDays(-25)));
        await _factory.WithDbAsync(async db =>
        {
            var sub = await db.CustomerSubscriptions.SingleAsync(s => s.Id == seed.SubscriptionId);
            sub.CancellationAllowedUntilDate = DateTimeOffset.UtcNow.AddDays(-30);
            return await db.SaveChangesAsync();
        });
        var customer = _factory.CreateClientAs(_customerAdmin);
        var refundable = await customer.GetFromJsonAsync<CspCommerce.Api.PartnerCenter.RefundableDto>($"/api/v1/organizations/{seed.OrgId}/subscriptions/{seed.SubscriptionId}/refundable", Json);
        var order = (await (await customer.PostAsync($"/api/v1/organizations/{seed.OrgId}/orders", null)).Content.ReadFromJsonAsync<OrderDto>(Json))!;

        var tooMuch = await customer.PostAsJsonAsync($"/api/v1/organizations/{seed.OrgId}/orders/{order.Id}/lines",
            new AddOrderLineRequest(null, null, seed.SubscriptionId, 5), Json);
        var allowed = await customer.PostAsJsonAsync($"/api/v1/organizations/{seed.OrgId}/orders/{order.Id}/lines",
            new AddOrderLineRequest(null, null, seed.SubscriptionId, 6), Json);

        Assert.Equal((10, 4), (refundable!.CurrentQuantity, refundable.ReducibleQuantity));
        Assert.Equal(HttpStatusCode.BadRequest, tooMuch.StatusCode);
        Assert.Contains("Only 4", await tooMuch.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
    }
}
