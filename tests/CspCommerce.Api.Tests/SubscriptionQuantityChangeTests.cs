using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Marketplace;
using CspCommerce.Api.PartnerCenter;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Tests;

/// <summary>
/// SUBS-QTY-01: changing the licenses of an existing subscription from "Mis suscripciones". The request is a one-line
/// order (QuantityChange) submitted at once; the partner's approval applies it in Partner Center (PATCH quantity)
/// through automatic provisioning and its guards. Reductions only within the portal's 6-day window. Partner Center is
/// the simulator.
/// </summary>
public sealed class SubscriptionQuantityChangeTests : IDisposable
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;

    private readonly Guid _tenant = Guid.NewGuid();
    private readonly TestUser _customerAdmin = TestUser.Customer();
    private readonly TestUser _customerUser = TestUser.Customer();
    private readonly TestUser _operator = TestUser.Operator();
    private readonly TestUser _platformAdmin = TestUser.Admin();
    private ApiFactory _factory = null!;
    private bool _catalogSeeded;
    private Guid? _orgId;

    public void Dispose() => _factory?.Dispose();

    private ApiFactory Create(string mode = "Live", bool autoProvision = true, bool allowlisted = true, int? windowHours = null)
    {
        var settings = new Dictionary<string, string>
        {
            ["PartnerCenter:Writes:Mode"] = mode,
            ["PartnerCenter:Writes:AutoProvision"] = autoProvision.ToString(),
            // PostgreSQL migrates after the host starts: pin the activation so the cutoff never races the test.
            ["PartnerCenter:Writes:AutoProvisionEnabledAt"] = DateTimeOffset.UtcNow.AddHours(-1).ToString("O"),
            ["PartnerCenter:Writes:TenantAllowlist:0"] = allowlisted ? _tenant.ToString() : Guid.NewGuid().ToString(),
            ["PartnerCenter:Writes:PartnerOnRecordAttestationAccepted"] = "true",
        };
        if (windowHours is { } hours)
        {
            settings["PartnerCenter:Writes:CancellationWindowHours"] = hours.ToString();
        }
        _factory = new ApiFactory { Settings = settings };
        return _factory;
    }

    private sealed record Seeded(Guid OrgId, Guid SubscriptionId);

    /// <param name="purchasedAt">Bought through the portal at this time (null: only mirrored from Partner Center).</param>
    /// <param name="pcUntil">Partner Center's cancellationAllowedUntilDate, locally and in the live resource.</param>
    private async Task<Seeded> SeedAsync(int quantity = 10, DateTimeOffset? purchasedAt = null, DateTimeOffset? pcUntil = null,
        (int, DateTimeOffset)[]? refundable = null, string kind = "license", string pcId = "pc-sub-1", string? productType = "OnlineServicesNCE")
    {
        // One customer organization per test; each call adds a subscription to it.
        _orgId ??= (await _factory.SeedOrganizationAsync("Qty " + Guid.NewGuid(),
            (_customerAdmin.ObjectId, OrganizationRole.CustomerAdmin), (_customerUser.ObjectId, OrganizationRole.CustomerUser))).Id;
        var orgId = _orgId.Value;
        var subId = await _factory.WithDbAsync(async db =>
        {
            (await db.Organizations.SingleAsync(x => x.Id == orgId)).PartnerCenterTenantId = _tenant;
            var azure = kind == "azure";
            if (!_catalogSeeded)
            {
                // One catalog item per offer: a subscription resolves to its exact offer.
                _catalogSeeded = true;
                var category = new ProductCategory { Name = "M365", Slug = "m365-" + Guid.NewGuid().ToString("N")[..6] };
                db.CatalogItems.AddRange(
                    new CatalogItem
                    {
                        Sku = "M365-BS-" + Guid.NewGuid().ToString("N")[..6],
                        Name = "Microsoft 365 Business Standard",
                        Category = category,
                        Kind = CatalogItemKind.Microsoft365License,
                        CostUsd = 10m,
                        DefaultMarginPercent = 25m,
                        IsPublished = true,
                        TermDuration = "P1Y",
                        BillingCycle = "monthly",
                        MinQuantity = 1,
                        MaxQuantity = 300,
                        PartnerCenterProductId = "CFQ7TTC0LH18",
                        PartnerCenterSkuId = "0001",
                        PartnerCenterAvailabilityId = "CFQ7TTC0J1FV",
                    },
                    new CatalogItem
                    {
                        Sku = "AZ-" + Guid.NewGuid().ToString("N")[..6],
                        Name = "Azure plan",
                        Category = category,
                        Kind = CatalogItemKind.AzurePlan,
                        IsPublished = true,
                        BillingCycle = "monthly",
                        PartnerCenterProductId = "DZH318Z0BPS6",
                        PartnerCenterSkuId = "0001",
                        PartnerCenterAvailabilityId = "DZH318Z0BPS6-0001",
                    });
            }
            var sub = new CustomerSubscription
            {
                OrganizationId = orgId,
                PartnerCenterSubscriptionId = pcId,
                OfferId = azure ? "DZH318Z0BPS6:0001:DZH318Z0BPS6-0001" : "CFQ7TTC0LH18:0001:CFQ7TTC0J1FV",
                OfferName = "Microsoft 365 Business Standard",
                FriendlyName = "Microsoft 365 Business Standard",
                ProductType = azure ? "Azure" : productType,
                TermDuration = azure ? null : "P1Y",
                BillingCycle = "monthly",
                Quantity = quantity,
                Status = "active",
                PurchasedAt = purchasedAt,
                CancellationAllowedUntilDate = pcUntil,
            };
            db.CustomerSubscriptions.Add(sub);
            await db.SaveChangesAsync();
            return sub.Id;
        });
        _factory.PartnerCenter.SubscriptionResources[pcId] = FakePartnerCenter.SubscriptionResource(pcId, quantity, pcUntil, refundable ?? []);
        return new Seeded(orgId, subId);
    }

    private static DateTimeOffset Seconds(DateTimeOffset value) =>
        new(value.Ticks - value.Ticks % TimeSpan.TicksPerSecond, value.Offset);

    private Task<HttpResponseMessage> ChangeAsync(Seeded seed, int newQuantity, bool accept = false, TestUser? as_ = null) =>
        _factory.CreateClientAs(as_ ?? _customerAdmin).PostAsJsonAsync(
            $"/api/v1/organizations/{seed.OrgId}/subscriptions/{seed.SubscriptionId}/quantity-change",
            new SubscriptionQuantityChangeRequest(newQuantity, accept), Json);

    private static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonObject>(Json))?["code"]?.GetValue<string>();

    private async Task<SubscriptionDto> SubscriptionAsync(Seeded seed) =>
        (await _factory.CreateClientAs(_customerAdmin).GetFromJsonAsync<List<SubscriptionDto>>($"/api/v1/organizations/{seed.OrgId}/subscriptions", Json))!
            .Single(s => s.Id == seed.SubscriptionId);

    private Task<HttpResponseMessage> ApproveAsync(OrderDto order) =>
        _factory.CreateClientAs(_operator).PostAsJsonAsync(
            $"/api/v1/organizations/{order.OrganizationId}/orders/{order.Id}/partner-approval", new OrderActionRequest(order.ConcurrencyStamp, null), Json);

    private async Task<OrderDto> WaitSettledAsync(OrderDto order)
    {
        var client = _factory.CreateClientAs(_platformAdmin);
        for (var i = 0; i < 1200; i++)
        {
            var current = (await client.GetFromJsonAsync<OrderDto>($"/api/v1/organizations/{order.OrganizationId}/orders/{order.Id}", Json))!;
            if (current.Status != OrderStatus.Provisioning)
            {
                return current;
            }
            await Task.Delay(50);
        }
        throw new TimeoutException("Provisioning did not finish.");
    }

    private async Task<OrderDto> RequestAsync(Seeded seed, int newQuantity, bool accept = true)
    {
        var response = await ChangeAsync(seed, newQuantity, accept);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<OrderDto>(Json))!;
    }

    [Fact]
    public async Task Increase_RequiresThePurchaseTerms_ThenSubmitsAOneLineOrder_ShownAsPendingApproval()
    {
        Create("Disabled", autoProvision: false);
        var seed = await SeedAsync(10, pcUntil: DateTimeOffset.UtcNow.AddDays(-30));

        var refused = await ChangeAsync(seed, 12, accept: false);
        var order = await RequestAsync(seed, 12);
        var sub = await SubscriptionAsync(seed);

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal(NceRules.PurchaseTermsRequiredCode, await CodeAsync(refused));
        Assert.Equal(OrderStatus.PendingPartnerReview, order.Status); // the customer admin's own request
        var line = Assert.Single(order.Lines);
        Assert.Equal((OrderLineKind.QuantityChange, 10, 12, seed.SubscriptionId), (line.Kind, line.PreviousQuantity!.Value, line.Quantity, line.TargetSubscriptionId!.Value));
        Assert.Equal(2 * line.UnitPriceUsd, line.LineTotalUsd);
        Assert.Equal(PurchaseTerms.Version, order.PurchaseTermsVersion);
        Assert.Equal("nce-6d-2026-11", order.PurchaseTermsVersion);
        Assert.Equal(_customerAdmin.ObjectId, order.PurchaseTermsAcceptedBy);
        Assert.True(sub.SupportsQuantityChange);
        Assert.Equal(10, sub.Quantity); // unchanged until Partner Center applies it
        Assert.NotNull(sub.QuantityChange);
        Assert.Equal((SubscriptionChangeState.PendingApproval, 10, 12, order.Id), (sub.QuantityChange!.State, sub.QuantityChange.PreviousQuantity, sub.QuantityChange.NewQuantity, sub.QuantityChange.OrderId));
    }

    [Fact]
    public async Task ACustomerUsersRequest_WaitsForTheCustomerAdmin_AndDoesNotTouchTheirCart()
    {
        Create("Disabled", autoProvision: false);
        var seed = await SeedAsync(10, DateTimeOffset.UtcNow.AddHours(-2));
        var user = _factory.CreateClientAs(_customerUser);
        Assert.Equal(HttpStatusCode.Created, (await user.PostAsync($"/api/v1/organizations/{seed.OrgId}/orders/draft", null)).StatusCode);

        var response = await ChangeAsync(seed, 8, as_: _customerUser);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var order = (await response.Content.ReadFromJsonAsync<OrderDto>(Json))!;
        Assert.Equal(OrderStatus.PendingCustomerApproval, order.Status);
        Assert.Null(order.PurchaseTermsAcceptedAt); // a reduction needs no purchase acceptance
        var drafts = await _factory.WithDbAsync(db => db.Orders.CountAsync(o => o.OrganizationId == seed.OrgId && o.Status == OrderStatus.Draft));
        Assert.Equal(1, drafts);
    }

    [Fact]
    public async Task ApprovedIncrease_IsPatchedInPartnerCenter_ThroughAutoProvision_AndShowsApplied()
    {
        Create("Live", autoProvision: true);
        var seed = await SeedAsync(10, pcUntil: DateTimeOffset.UtcNow.AddDays(-30));
        var order = await RequestAsync(seed, 15);

        var approval = await ApproveAsync(order);
        var settled = await WaitSettledAsync(order);

        Assert.Equal(HttpStatusCode.OK, approval.StatusCode);
        Assert.Equal(OrderStatus.Provisioned, settled.Status);
        var patch = Assert.Single(_factory.PartnerCenter.Writes);
        Assert.Equal(HttpMethod.Patch, patch.Method);
        Assert.EndsWith($"/customers/{_tenant}/subscriptions/pc-sub-1", patch.PathAndQuery);
        Assert.Equal(15, JsonNode.Parse(patch.Body!)!["quantity"]!.GetValue<int>());
        Assert.NotNull(patch.RequestId); // MS-RequestId of the operation (idempotency)
        var op = Assert.Single(await _factory.WithDbAsync(db => db.ProvisioningOperations.AsNoTracking().Where(p => p.OrderId == order.Id).ToListAsync()));
        Assert.Equal(op.RequestId.ToString(), patch.RequestId);
        var sub = await SubscriptionAsync(seed);
        Assert.Equal(15, sub.Quantity);
        Assert.Equal(SubscriptionChangeState.Applied, sub.QuantityChange!.State);

        // A second approval of the same order cannot repeat the write.
        Assert.Equal(HttpStatusCode.Conflict, (await ApproveAsync(settled)).StatusCode);
        Assert.Single(_factory.PartnerCenter.Writes);
    }

    [Fact]
    public async Task ReductionWithinSixDays_IsApplied_ButNotOnceSixDaysPassed_EvenWithinMicrosoftsSeven()
    {
        Create("Live", autoProvision: true);
        // Bought 2 hours ago: Microsoft refunds until purchase + 168 h; the portal allows until purchase + 144 h.
        var purchased = DateTimeOffset.UtcNow.AddHours(-2);
        var seed = await SeedAsync(10, purchased, purchased.AddHours(168), [(10, purchased.AddHours(168))]);

        var order = await RequestAsync(seed, 7, accept: false);
        await ApproveAsync(order);
        var settled = await WaitSettledAsync(order);

        Assert.Equal(OrderStatus.Provisioned, settled.Status);
        Assert.Equal(7, JsonNode.Parse(Assert.Single(_factory.PartnerCenter.Writes).Body!)!["quantity"]!.GetValue<int>());
        Assert.Equal(7, (await SubscriptionAsync(seed)).Quantity);

        // 150 hours after the purchase: inside Microsoft's 7 days, outside the portal's 6.
        var late = Seconds(DateTimeOffset.UtcNow.AddHours(-150)); // whole seconds: PostgreSQL keeps microseconds
        var other = await SeedAsync(10, late, late.AddHours(168), [(10, late.AddHours(168))], pcId: "pc-sub-2");
        var refused = await ChangeAsync(other, 9);
        var sub = await SubscriptionAsync(other);

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal(NceRules.QuantityWindowClosedCode, await CodeAsync(refused));
        Assert.Equal(late.AddHours(144), sub.CancelAllowedUntil);
        // An increase is always allowed.
        Assert.Equal(HttpStatusCode.OK, (await ChangeAsync(other, 11, accept: true)).StatusCode);
    }

    [Fact]
    public async Task ReductionApprovedAfterTheWindowCloses_IsRefusedAtApproval_AndNothingIsSent()
    {
        Create("Live", autoProvision: true);
        var purchased = DateTimeOffset.UtcNow.AddHours(-2);
        var seed = await SeedAsync(10, purchased, purchased.AddHours(168), [(10, purchased.AddHours(168))]);
        var order = await RequestAsync(seed, 8, accept: false);
        // Before the partner reviews it, the window closes (locally and in Partner Center).
        var expired = DateTimeOffset.UtcNow.AddHours(-1);
        await _factory.WithDbAsync(async db =>
        {
            var sub = await db.CustomerSubscriptions.SingleAsync(s => s.Id == seed.SubscriptionId);
            sub.PurchasedAt = DateTimeOffset.UtcNow.AddHours(-145);
            sub.CancellationAllowedUntilDate = expired;
            return await db.SaveChangesAsync();
        });
        _factory.PartnerCenter.SubscriptionResources["pc-sub-1"] = FakePartnerCenter.SubscriptionResource("pc-sub-1", 10, expired, [(10, expired)]);

        var approval = await ApproveAsync(order);

        Assert.Equal(HttpStatusCode.Conflict, approval.StatusCode);
        Assert.Equal(NceRules.QuantityWindowClosedCode, await CodeAsync(approval));
        Assert.Empty(_factory.PartnerCenter.Writes);
    }

    [Theory]
    [InlineData(0, NceRules.QuantityBelowMinimumCode)]
    [InlineData(-3, NceRules.QuantityBelowMinimumCode)]
    [InlineData(10, NceRules.QuantityUnchangedCode)]
    [InlineData(301, NceRules.QuantityAboveMaximumCode)]
    public async Task InvalidQuantities_AreRefusedWithAStableCode(int newQuantity, string code)
    {
        Create("Disabled", autoProvision: false);
        var seed = await SeedAsync(10, DateTimeOffset.UtcNow.AddHours(-1));

        var response = await ChangeAsync(seed, newQuantity, accept: true);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(code, await CodeAsync(response));
    }

    [Fact]
    public async Task AzurePlan_NotYetSynced_AndPendingChanges_AreRefused()
    {
        Create("Disabled", autoProvision: false);
        var azure = await SeedAsync(1, kind: "azure", pcId: "azure-1");
        var placeholder = await SeedAsync(5, DateTimeOffset.UtcNow.AddMinutes(-10), pcId: CustomerSubscription.PlaceholderIdPrefix + "pc-order-9");
        var nonNce = await SeedAsync(5, pcId: "legacy-1", productType: "Azure");
        var normal = await SeedAsync(10, pcUntil: DateTimeOffset.UtcNow.AddDays(-30));

        var azureResponse = await ChangeAsync(azure, 2, accept: true);
        var placeholderResponse = await ChangeAsync(placeholder, 6, accept: true);
        var nonNceResponse = await ChangeAsync(nonNce, 6, accept: true);
        await RequestAsync(normal, 12);
        var second = await ChangeAsync(normal, 13, accept: true);
        // The cart path follows the same rule.
        var customer = _factory.CreateClientAs(_customerAdmin);
        var draft = (await (await customer.PostAsync($"/api/v1/organizations/{normal.OrgId}/orders/draft", null)).Content.ReadFromJsonAsync<OrderDto>(Json))!;
        var viaCart = await customer.PostAsJsonAsync($"/api/v1/organizations/{normal.OrgId}/orders/{draft.Id}/lines",
            new AddOrderLineRequest(null, null, normal.SubscriptionId, 14), Json);

        Assert.Equal(NceRules.QuantityNotSupportedCode, await CodeAsync(azureResponse));
        Assert.False((await SubscriptionAsync(azure)).SupportsQuantityChange);
        Assert.Equal(NceRules.SubscriptionNotYetSyncedCode, await CodeAsync(placeholderResponse));
        Assert.Equal(NceRules.QuantityNotSupportedCode, await CodeAsync(nonNceResponse));
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal(NceRules.QuantityChangePendingCode, await CodeAsync(second));
        Assert.Equal(NceRules.QuantityChangePendingCode, await CodeAsync(viaCart));
    }

    [Fact]
    public async Task OnlyMembersOfTheOrganization_CanRequestAChange()
    {
        Create("Disabled", autoProvision: false);
        var seed = await SeedAsync(10);

        var stranger = await ChangeAsync(seed, 12, accept: true, as_: TestUser.Customer());
        var partner = await ChangeAsync(seed, 12, accept: true, as_: _operator);

        Assert.Equal(HttpStatusCode.NotFound, stranger.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, partner.StatusCode);
    }

    [Fact]
    public async Task PartnerCenterRejection_ShowsAsFailed_WithACode_AndAllowsANewRequest()
    {
        Create("Live", autoProvision: true);
        var seed = await SeedAsync(10, pcUntil: DateTimeOffset.UtcNow.AddDays(-30));
        _factory.PartnerCenter.PatchFailureStatus = HttpStatusCode.BadRequest;
        var order = await RequestAsync(seed, 12);

        await ApproveAsync(order);
        var settled = await WaitSettledAsync(order);
        var sub = await SubscriptionAsync(seed);

        Assert.Equal(OrderStatus.ProvisioningFailed, settled.Status);
        Assert.Equal((SubscriptionChangeState.Failed, NceRules.QuantityApplyFailedCode), (sub.QuantityChange!.State, sub.QuantityChange.Code));
        Assert.Equal(10, sub.Quantity);
        // A rejected write leaves nothing in flight: the customer can ask again.
        _factory.PartnerCenter.PatchFailureStatus = null;
        Assert.Equal(HttpStatusCode.OK, (await ChangeAsync(seed, 12, accept: true)).StatusCode);
    }

    [Fact]
    public async Task UncertainOutcome_NeedsReconciliation_AndBlocksFurtherChanges()
    {
        Create("Live", autoProvision: true);
        var seed = await SeedAsync(10, pcUntil: DateTimeOffset.UtcNow.AddDays(-30));
        _factory.PartnerCenter.PatchFailureStatus = HttpStatusCode.BadGateway;
        var order = await RequestAsync(seed, 12);

        await ApproveAsync(order);
        await WaitSettledAsync(order);
        var sub = await SubscriptionAsync(seed);
        var again = await ChangeAsync(seed, 13, accept: true);

        Assert.Equal((SubscriptionChangeState.Failed, NceRules.QuantityNeedsReconciliationCode), (sub.QuantityChange!.State, sub.QuantityChange.Code));
        Assert.Equal(NceRules.QuantityChangePendingCode, await CodeAsync(again));
        Assert.Single(_factory.PartnerCenter.Writes); // never resent blindly
    }

    [Fact]
    public async Task OutsideTheAllowlist_TheApprovalDoesNotWrite_AndTheChangeShowsAsApplying()
    {
        Create("Live", autoProvision: true, allowlisted: false);
        var seed = await SeedAsync(10, pcUntil: DateTimeOffset.UtcNow.AddDays(-30));
        var order = await RequestAsync(seed, 12);

        var approval = await ApproveAsync(order);
        var sub = await SubscriptionAsync(seed);

        Assert.Equal(HttpStatusCode.OK, approval.StatusCode);
        Assert.Equal(OrderStatus.Approved, (await approval.Content.ReadFromJsonAsync<OrderDto>(Json))!.Status);
        Assert.Empty(_factory.PartnerCenter.Writes);
        Assert.Equal(SubscriptionChangeState.Applying, sub.QuantityChange!.State); // approved, waiting for a platform admin
    }

    [Fact]
    public async Task TheWindow_IsConfigurable()
    {
        Create("Disabled", autoProvision: false, windowHours: 168);
        // 150 hours after the purchase: outside 144 h, inside a 168 h window.
        var late = DateTimeOffset.UtcNow.AddHours(-150);
        var seed = await SeedAsync(10, late);

        var response = await ChangeAsync(seed, 9);
        var sub = await SubscriptionAsync(seed);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(168, sub.CancellationWindowHours);
    }
}
