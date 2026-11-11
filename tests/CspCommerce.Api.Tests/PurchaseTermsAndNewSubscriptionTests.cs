using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Marketplace;
using CspCommerce.Api.PartnerCenter;
using CspCommerce.Api.Provisioning;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace CspCommerce.Api.Tests;

/// <summary>
/// CART-TERMS-01 (purchase conditions accepted before submitting) and SUBS-NEW-01 (purchased subscriptions show at once,
/// reconcile with Partner Center, and can be cancelled only within the portal's 6-day window, SUBS-QTY-01). Partner Center is the simulator.
/// </summary>
public sealed class PurchaseTermsAndNewSubscriptionTests : IDisposable
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;

    private readonly Guid _tenant = Guid.NewGuid();
    private readonly TestUser _customerAdmin = TestUser.Customer();
    private readonly TestUser _operator = TestUser.Operator();
    private readonly TestUser _platformAdmin = TestUser.Admin();
    private ApiFactory _factory = null!;

    public void Dispose() => _factory?.Dispose();

    private ApiFactory Create(string mode = "Live", bool autoProvision = false)
    {
        _factory = new ApiFactory
        {
            Settings = new Dictionary<string, string>
            {
                ["PartnerCenter:Writes:Mode"] = mode,
                ["PartnerCenter:Writes:AutoProvision"] = autoProvision.ToString(),
                ["PartnerCenter:Writes:AutoProvisionEnabledAt"] = DateTimeOffset.UtcNow.AddHours(-1).ToString("O"),
                ["PartnerCenter:Writes:TenantAllowlist:0"] = _tenant.ToString(),
                ["PartnerCenter:Writes:PartnerOnRecordAttestationAccepted"] = "true",
            },
        };
        return _factory;
    }

    private sealed record Seeded(Guid OrgId, Guid ItemId, Guid AzurePlanId);

    private async Task<Seeded> SeedAsync()
    {
        var org = await _factory.SeedOrganizationAsync("Terms " + Guid.NewGuid(), (_customerAdmin.ObjectId, OrganizationRole.CustomerAdmin));
        var (itemId, azureId) = await _factory.WithDbAsync(async db =>
        {
            (await db.Organizations.SingleAsync(x => x.Id == org.Id)).PartnerCenterTenantId = _tenant;
            var category = new ProductCategory { Name = "M365", Slug = "m365-" + Guid.NewGuid().ToString("N")[..6] };
            var item = new CatalogItem
            {
                Sku = "M365-E5-" + Guid.NewGuid().ToString("N")[..6],
                Name = "Microsoft 365 E5",
                Category = category,
                CostUsd = 57m,
                DefaultMarginPercent = 10m,
                IsPublished = true,
                TermDuration = "P1Y",
                BillingCycle = "monthly",
                PartnerCenterProductId = "CFQ7TTC0LFLZ",
                PartnerCenterSkuId = "0002",
                PartnerCenterAvailabilityId = "CFQ7TTC0LFK5",
            };
            var azure = new CatalogItem
            {
                Sku = "AZURE-PLAN-" + Guid.NewGuid().ToString("N")[..6],
                Name = "Azure plan",
                Category = category,
                Kind = CatalogItemKind.AzurePlan,
                CostUsd = 0m,
                IsPublished = true,
                BillingCycle = "monthly",
                PartnerCenterProductId = "DZH318Z0BPS6",
                PartnerCenterSkuId = "0001",
                PartnerCenterAvailabilityId = "DZH318Z0BPS6-0001",
            };
            db.CatalogItems.AddRange(item, azure);
            await db.SaveChangesAsync();
            return (item.Id, azure.Id);
        });
        return new Seeded(org.Id, itemId, azureId);
    }

    private HttpClient Customer => _factory.CreateClientAs(_customerAdmin);

    private async Task<OrderDto> DraftWithAsync(Guid orgId, params AddOrderLineRequest[] lines)
    {
        var order = (await (await Customer.PostAsync($"/api/v1/organizations/{orgId}/orders", null)).Content.ReadFromJsonAsync<OrderDto>(Json))!;
        foreach (var line in lines)
        {
            var added = await Customer.PostAsJsonAsync($"/api/v1/organizations/{orgId}/orders/{order.Id}/lines", line, Json);
            Assert.Equal(HttpStatusCode.OK, added.StatusCode);
            order = (await added.Content.ReadFromJsonAsync<OrderDto>(Json))!;
        }
        return order;
    }

    private Task<HttpResponseMessage> SubmitAsync(OrderDto order, bool accept) =>
        Customer.PostAsJsonAsync($"/api/v1/organizations/{order.OrganizationId}/orders/{order.Id}/submit",
            new OrderActionRequest(order.ConcurrencyStamp, null, accept), Json);

    private async Task<OrderDto> ApproveAsync(OrderDto order)
    {
        var approved = await _factory.CreateClientAs(_operator).PostAsJsonAsync(
            $"/api/v1/organizations/{order.OrganizationId}/orders/{order.Id}/partner-approval", new OrderActionRequest(order.ConcurrencyStamp, null), Json);
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        return (await approved.Content.ReadFromJsonAsync<OrderDto>(Json))!;
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonObject>(Json))?["code"]?.GetValue<string>();

    private async Task<List<SubscriptionDto>> SubscriptionsAsync(Guid orgId) =>
        (await Customer.GetFromJsonAsync<List<SubscriptionDto>>($"/api/v1/organizations/{orgId}/subscriptions", Json))!;

    private async Task<OrderDto> WaitProvisionedAsync(OrderDto order)
    {
        var client = _factory.CreateClientAs(_platformAdmin);
        for (var i = 0; i < 1200; i++)
        {
            var current = (await client.GetFromJsonAsync<OrderDto>($"/api/v1/organizations/{order.OrganizationId}/orders/{order.Id}", Json))!;
            if (current.Status is not (OrderStatus.Provisioning or OrderStatus.Approved))
            {
                return current;
            }
            await Task.Delay(50);
        }
        throw new TimeoutException("Provisioning did not finish.");
    }

    private Task<Guid> SeedSubscriptionAsync(Guid orgId, string pcId, DateTimeOffset? cancelUntil, DateTimeOffset? purchasedAt = null,
        string? term = "P1Y", string? productType = "OnlineServicesNCE") =>
        _factory.WithDbAsync(async db =>
        {
            var sub = new CustomerSubscription
            {
                OrganizationId = orgId,
                PartnerCenterSubscriptionId = pcId,
                OfferId = "CFQ7TTC0LFLZ:0002:CFQ7TTC0LFK5",
                OfferName = "Microsoft 365 E5",
                ProductType = productType,
                TermDuration = term,
                BillingCycle = "monthly",
                Quantity = 1,
                Status = "active",
                CancellationAllowedUntilDate = cancelUntil,
                PurchasedAt = purchasedAt,
            };
            db.CustomerSubscriptions.Add(sub);
            await db.SaveChangesAsync();
            return sub.Id;
        });

    // ---- CART-TERMS-01 ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Submit_WithTermLicenses_RequiresExplicitAcceptance_AndRecordsWhoAndWhen()
    {
        Create("Disabled");
        var seed = await SeedAsync();
        var order = await DraftWithAsync(seed.OrgId, new AddOrderLineRequest(seed.ItemId, 1, null, null));

        var refused = await SubmitAsync(order, accept: false);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal(NceRules.PurchaseTermsRequiredCode, await CodeAsync(refused));

        var before = DateTimeOffset.UtcNow.AddSeconds(-5);
        var accepted = await SubmitAsync(order, accept: true);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        var submitted = (await accepted.Content.ReadFromJsonAsync<OrderDto>(Json))!;
        Assert.Equal(OrderStatus.PendingPartnerReview, submitted.Status);
        Assert.Equal(_customerAdmin.ObjectId, submitted.PurchaseTermsAcceptedBy);
        Assert.True(submitted.PurchaseTermsAcceptedAt >= before);
        Assert.Equal(PurchaseTerms.Version, submitted.PurchaseTermsVersion);

        // The acceptance is part of the order's audited change.
        var audited = await _factory.WithDbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.EntityId == order.Id && a.Action == "Updated").ToListAsync());
        Assert.Contains(audited, a => a.ChangedProperties != null && a.ChangedProperties.Contains(nameof(Order.PurchaseTermsAcceptedAt)));
    }

    [Fact]
    public async Task Submit_AzurePlanOnly_NeedsNoAcceptance()
    {
        Create("Disabled");
        var seed = await SeedAsync();
        var order = await DraftWithAsync(seed.OrgId, new AddOrderLineRequest(seed.AzurePlanId, 1, null, null));

        var response = await SubmitAsync(order, accept: false);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null((await response.Content.ReadFromJsonAsync<OrderDto>(Json))!.PurchaseTermsAcceptedAt);
    }

    [Theory]
    [InlineData(OrderLineKind.NewSubscription, "P1Y", "annual", 5, null, true)]
    [InlineData(OrderLineKind.NewSubscription, "P1M", "monthly", 1, null, true)]
    [InlineData(OrderLineKind.NewSubscription, null, "monthly", 1, null, false)] // Azure plan: consumption, no term
    [InlineData(OrderLineKind.NewSubscription, "P1Y", "none", 1, null, false)]
    [InlineData(OrderLineKind.QuantityChange, "P1Y", "annual", 12, 10, true)]
    [InlineData(OrderLineKind.QuantityChange, "P1Y", "annual", 8, 10, false)]
    [InlineData(OrderLineKind.Cancellation, "P1Y", "annual", 0, 10, false)]
    public void TermCommitment_IsOnlyNewTermLicensesAndIncreases(OrderLineKind kind, string? term, string cycle, int quantity, int? previous, bool expected) =>
        Assert.Equal(expected, PurchaseTerms.IsTermCommitment(new OrderLine
        {
            Kind = kind,
            TermDuration = term,
            BillingCycle = cycle,
            Quantity = quantity,
            PreviousQuantity = previous,
        }));

    // ---- SUBS-NEW-01: shows at once and reconciles ---------------------------------------------------------------------

    [Fact]
    public async Task LivePurchase_ShowsInMySubscriptions_Immediately_AsSyncing_WithTheFallbackWindow()
    {
        Create("Live", autoProvision: true);
        var seed = await SeedAsync();
        var draft = await DraftWithAsync(seed.OrgId, new AddOrderLineRequest(seed.ItemId, 1, null, null));
        var submitted = (await (await SubmitAsync(draft, accept: true)).Content.ReadFromJsonAsync<OrderDto>(Json))!;
        var before = DateTimeOffset.UtcNow.AddSeconds(-5);

        var order = await WaitProvisionedAsync(await ApproveAsync(submitted));

        Assert.Equal(OrderStatus.Provisioned, order.Status);
        var sub = Assert.Single(await SubscriptionsAsync(seed.OrgId));
        Assert.StartsWith("pc-sub-", sub.PartnerCenterSubscriptionId); // the subscriptionId of the checkout response
        Assert.Equal("Microsoft 365 E5", sub.FriendlyName);
        Assert.Equal(1, sub.Quantity);
        Assert.Equal("active", sub.Status);
        Assert.Equal(("P1Y", "monthly"), (sub.TermDuration, sub.BillingCycle));
        Assert.Equal(order.Id, sub.SourceOrderId);
        Assert.Equal(order.Number, sub.SourceOrderNumber);
        Assert.NotNull(sub.PendingSourceSince);
        Assert.True(sub.IsTermBased);
        Assert.False(sub.AwaitingSubscriptionId);
        // Partner Center did not return the resource yet: the portal's window, purchase + 144 hours (SUBS-QTY-01).
        Assert.True(sub.PurchasedAt >= before);
        Assert.Equal(sub.PurchasedAt!.Value.AddHours(144), sub.CancelAllowedUntil);
        Assert.Equal(144, sub.CancellationWindowHours);
    }

    [Fact]
    public async Task LivePurchase_UsesPartnerCentersCancellationDate_WhenTheResourceIsReadable()
    {
        Create("Live", autoProvision: true);
        var seed = await SeedAsync();
        var draft = await DraftWithAsync(seed.OrgId, new AddOrderLineRequest(seed.ItemId, 1, null, null));
        var submitted = (await (await SubmitAsync(draft, accept: true)).Content.ReadFromJsonAsync<OrderDto>(Json))!;
        // Microsoft's date is earlier than purchase + 144 h (e.g. a renewal): it decides, minus the 24 h margin.
        var soon = DateTimeOffset.UtcNow.AddHours(100);
        var pcUntil = new DateTimeOffset(soon.Year, soon.Month, soon.Day, soon.Hour, soon.Minute, soon.Second, TimeSpan.Zero);
        var order = await WaitProvisionedAsync(await ApproveAsync(submitted));
        // Microsoft starts returning the subscription (the simulator 404s it until now).
        var listed = Assert.Single(await SubscriptionsAsync(seed.OrgId));
        _factory.PartnerCenter.SubscriptionResources[listed.PartnerCenterSubscriptionId] =
            FakePartnerCenter.SubscriptionResource(listed.PartnerCenterSubscriptionId, 1, pcUntil);

        // The pending pass reads it by ID (read-only) and takes Partner Center's date as the source of truth.
        var confirmed = await _factory.WithDbAsync(db => PurchasedSubscriptions.ConfirmPendingAsync(db,
            _factory.Services.GetRequiredService<IPartnerCenterClient>(), DateTimeOffset.UtcNow, NullLogger.Instance, CancellationToken.None));

        Assert.Equal(OrderStatus.Provisioned, order.Status);
        Assert.Equal(1, confirmed);
        var sub = Assert.Single(await SubscriptionsAsync(seed.OrgId));
        Assert.Null(sub.PendingSourceSince);
        Assert.Equal(pcUntil.AddHours(-24), sub.CancelAllowedUntil);
        Assert.DoesNotContain(_factory.PartnerCenter.Writes, w => w.Method == HttpMethod.Patch);
    }

    [Fact]
    public async Task Sync_ReconcilesAPurchaseRecordedWithoutId_ByPartnerCenterOrder_WithoutDuplicates()
    {
        Create("Disabled");
        var seed = await SeedAsync();
        var lineId = Guid.NewGuid();
        await _factory.WithDbAsync(async db =>
        {
            db.CustomerSubscriptions.Add(new CustomerSubscription
            {
                OrganizationId = seed.OrgId,
                PartnerCenterSubscriptionId = CustomerSubscription.PlaceholderIdPrefix + "pc-order-42",
                PartnerCenterOrderId = "pc-order-42",
                OfferId = "CFQ7TTC0LH18:0001:CFQ7TTC0J1FV",
                OfferName = "Business Basic",
                TermDuration = "P1M",
                Quantity = 2,
                Status = "active",
                SourceOrderLineId = lineId,
                PurchasedAt = DateTimeOffset.UtcNow.AddMinutes(-30),
                PendingSourceSince = DateTimeOffset.UtcNow.AddMinutes(-30),
            });
            return await db.SaveChangesAsync();
        });
        var placeholder = Assert.Single(await SubscriptionsAsync(seed.OrgId));
        Assert.True(placeholder.AwaitingSubscriptionId);

        // Partner Center has no ID for it yet: it cannot be cancelled or changed.
        var draft = await DraftWithAsync(seed.OrgId);
        var cancel = await Customer.PostAsJsonAsync($"/api/v1/organizations/{seed.OrgId}/orders/{draft.Id}/lines",
            new AddOrderLineRequest(null, null, placeholder.Id, null, Cancel: true), Json);
        Assert.Equal(NceRules.SubscriptionNotYetSyncedCode, await CodeAsync(cancel));

        // A first sync that does not list it yet keeps it as syncing (not "missing in Microsoft").
        using var scope = _factory.Services.CreateScope();
        var sync = scope.ServiceProvider.GetRequiredService<PartnerCenterSyncService>();
        await _factory.WithDbAsync(db => sync.SyncSubscriptionsAsync(db, "t", CancellationToken.None));
        var stillPending = Assert.Single(await SubscriptionsAsync(seed.OrgId));
        Assert.Null(stillPending.MissingFromSourceSince);
        Assert.NotNull(stillPending.PendingSourceSince);

        // Then Microsoft lists it, with the order that created it.
        _factory.PartnerCenter.Subscriptions[_tenant] =
            [FakePartnerCenter.Subscription("real-sub-42", "Microsoft 365 Business Basic", quantity: 2) with { OrderId = "pc-order-42" }];
        await _factory.WithDbAsync(db => sync.SyncSubscriptionsAsync(db, "t", CancellationToken.None));

        var reconciled = Assert.Single(await SubscriptionsAsync(seed.OrgId));
        Assert.Equal(placeholder.Id, reconciled.Id);
        Assert.Equal("real-sub-42", reconciled.PartnerCenterSubscriptionId);
        Assert.Null(reconciled.PendingSourceSince);
        Assert.False(reconciled.AwaitingSubscriptionId);
        Assert.NotNull(reconciled.PurchasedAt);
        // No cancellationAllowedUntilDate from Partner Center: the portal's purchase + 144 h applies.
        Assert.Equal(reconciled.PurchasedAt!.Value.AddHours(144), reconciled.CancelAllowedUntil);
    }

    [Fact]
    public async Task AzurePlan_HasNoCancellationWindow()
    {
        Create("Disabled");
        var seed = await SeedAsync();
        await SeedSubscriptionAsync(seed.OrgId, "azure-1", null, DateTimeOffset.UtcNow.AddHours(-1), term: null, productType: "Azure");

        var sub = Assert.Single(await SubscriptionsAsync(seed.OrgId));

        Assert.False(sub.IsTermBased);
        Assert.Null(sub.CancelAllowedUntil);
    }

    // ---- SUBS-NEW-01: cancellation window -----------------------------------------------------------------------------

    [Fact]
    public async Task CancellationOutsideTheWindow_IsRefusedWithAStableCode()
    {
        Create("Disabled");
        var seed = await SeedAsync();
        var closed = await SeedSubscriptionAsync(seed.OrgId, "closed-1", DateTimeOffset.UtcNow.AddMinutes(-1));
        // No Partner Center date: purchase + 144 h decides (6.5 days ago is outside although Microsoft's 7 days are not over,
        // 1 hour ago inside).
        var oldPurchase = await SeedSubscriptionAsync(seed.OrgId, "old-1", null, DateTimeOffset.UtcNow.AddHours(-156));
        var newPurchase = await SeedSubscriptionAsync(seed.OrgId, "new-1", null, DateTimeOffset.UtcNow.AddHours(-1));
        var draft = await DraftWithAsync(seed.OrgId);
        Task<HttpResponseMessage> Cancel(Guid id) => Customer.PostAsJsonAsync($"/api/v1/organizations/{seed.OrgId}/orders/{draft.Id}/lines",
            new AddOrderLineRequest(null, null, id, null, Cancel: true), Json);

        var closedResponse = await Cancel(closed);
        var oldResponse = await Cancel(oldPurchase);
        var newResponse = await Cancel(newPurchase);

        Assert.Equal(HttpStatusCode.BadRequest, closedResponse.StatusCode);
        Assert.Equal(NceRules.CancellationWindowClosedCode, await CodeAsync(closedResponse));
        Assert.Equal(NceRules.CancellationWindowClosedCode, await CodeAsync(oldResponse));
        Assert.Equal(HttpStatusCode.OK, newResponse.StatusCode);
    }

    [Fact]
    public async Task CancellationApprovedAfterTheWindowCloses_IsRefusedWithAStableCode_AndNothingIsSent()
    {
        Create("Live", autoProvision: true);
        var seed = await SeedAsync();
        var subId = await SeedSubscriptionAsync(seed.OrgId, "pc-sub-1", DateTimeOffset.UtcNow.AddDays(2));
        var draft = await DraftWithAsync(seed.OrgId, new AddOrderLineRequest(null, null, subId, null, Cancel: true));
        var submitted = (await (await SubmitAsync(draft, accept: false)).Content.ReadFromJsonAsync<OrderDto>(Json))!;
        Assert.Equal(OrderStatus.PendingPartnerReview, submitted.Status); // a cancellation alone needs no purchase acceptance

        // The window closes before the partner reviews the order.
        await _factory.WithDbAsync(async db =>
        {
            (await db.CustomerSubscriptions.SingleAsync(s => s.Id == subId)).CancellationAllowedUntilDate = DateTimeOffset.UtcNow.AddMinutes(-1);
            return await db.SaveChangesAsync();
        });
        var approval = await _factory.CreateClientAs(_operator).PostAsJsonAsync(
            $"/api/v1/organizations/{seed.OrgId}/orders/{submitted.Id}/partner-approval", new OrderActionRequest(submitted.ConcurrencyStamp, null), Json);

        Assert.Equal(HttpStatusCode.Conflict, approval.StatusCode);
        Assert.Equal(NceRules.CancellationWindowClosedCode, await CodeAsync(approval));
        Assert.Empty(_factory.PartnerCenter.Writes);
    }

    [Fact]
    public async Task CancellationInsideTheWindow_GoesThroughTheGate_PatchesStatusDeleted_AndShowsAsCancelled()
    {
        Create("Live", autoProvision: true);
        var seed = await SeedAsync();
        var until = DateTimeOffset.UtcNow.AddDays(6);
        var subId = await SeedSubscriptionAsync(seed.OrgId, "pc-sub-1", until);
        var resource = FakePartnerCenter.SubscriptionResource("pc-sub-1", 1, until);
        // QTY-GUARD-01: the live resource is the same product as the local subscription (the target guard checks it).
        resource["offerId"] = "CFQ7TTC0LFLZ:0002:CFQ7TTC0LFK5";
        _factory.PartnerCenter.SubscriptionResources["pc-sub-1"] = resource;
        var draft = await DraftWithAsync(seed.OrgId, new AddOrderLineRequest(null, null, subId, null, Cancel: true));
        var submitted = (await (await SubmitAsync(draft, accept: false)).Content.ReadFromJsonAsync<OrderDto>(Json))!;

        var order = await WaitProvisionedAsync(await ApproveAsync(submitted));

        Assert.Equal(OrderStatus.Provisioned, order.Status);
        var patch = Assert.Single(_factory.PartnerCenter.Writes);
        Assert.Equal(HttpMethod.Patch, patch.Method);
        Assert.Equal("deleted", JsonNode.Parse(patch.Body!)!["status"]!.GetValue<string>());
        Assert.Equal("deleted", Assert.Single(await SubscriptionsAsync(seed.OrgId)).Status);
    }

    [Fact]
    public void ValidateCancellation_PrefersPartnerCentersDate_ThenThePurchaseFallback()
    {
        var now = new DateTimeOffset(2026, 11, 9, 12, 0, 0, TimeSpan.Zero);
        NceSubscriptionState State(DateTimeOffset? until) => new("s", "active", 1, false, until, []);

        Assert.True(NceRules.ValidateCancellation(State(now.AddHours(1)), now).Allowed);
        // Partner Center's closed date wins over a fallback that would still be open.
        Assert.False(NceRules.ValidateCancellation(State(now.AddHours(-1)), now, now.AddDays(3)).Allowed);
        Assert.True(NceRules.ValidateCancellation(State(null), now, now.AddHours(2)).Allowed);
        var denied = NceRules.ValidateCancellation(State(null), now, now.AddHours(-2));
        Assert.False(denied.Allowed);
        Assert.StartsWith(NceRules.CancellationWindowClosedCode, denied.Reason);
        Assert.False(NceRules.ValidateCancellation(State(null), now).Allowed);
        // SUBS-QTY-01: Partner Center's date minus the margin, and never later than the portal's own deadline.
        var margin = TimeSpan.FromHours(24);
        Assert.False(NceRules.ValidateCancellation(State(now.AddHours(23)), now, null, margin).Allowed);
        Assert.True(NceRules.ValidateCancellation(State(now.AddHours(25)), now, null, margin).Allowed);
        Assert.False(NceRules.ValidateCancellation(State(now.AddDays(5)), now, now.AddMinutes(-1), margin).Allowed);
    }

    [Fact]
    public void CancelAllowedUntil_IsTheEarlierOf_PartnerCentersDateMinus24h_AndPurchasePlus144h_ForTermSubscriptionsOnly()
    {
        var window = CancellationWindow.DefaultPortal;
        var purchased = new DateTimeOffset(2026, 11, 9, 10, 0, 0, TimeSpan.Zero);
        CustomerSubscription Sub(string? term, string? type, DateTimeOffset? pc) => new()
        {
            PartnerCenterSubscriptionId = "x",
            TermDuration = term,
            ProductType = type,
            PurchasedAt = purchased,
            CancellationAllowedUntilDate = pc,
        };

        Assert.Equal(purchased.AddDays(6), Sub("P1M", "OnlineServicesNCE", null).CancelAllowedUntil(window));
        // Partner Center's date earlier than the purchase rule (e.g. after a renewal): its date minus the 24 h margin.
        Assert.Equal(purchased.AddDays(1), Sub("P1Y", "OnlineServicesNCE", purchased.AddDays(2)).CancelAllowedUntil(window));
        // Partner Center's 7 days (or later): the portal still closes at purchase + 144 h.
        Assert.Equal(purchased.AddHours(144), Sub("P1Y", "OnlineServicesNCE", purchased.AddHours(168)).CancelAllowedUntil(window));
        Assert.Equal(purchased.AddHours(144), Sub("P1Y", "OnlineServicesNCE", purchased.AddDays(30)).CancelAllowedUntil(window));
        // Mirrored from Partner Center only (no portal purchase): its date minus the margin.
        Assert.Equal(purchased.AddDays(4), new CustomerSubscription
        {
            PartnerCenterSubscriptionId = "y",
            TermDuration = "P1Y",
            CancellationAllowedUntilDate = purchased.AddDays(5),
        }.CancelAllowedUntil(window));
        Assert.Null(Sub(null, "Azure", null).CancelAllowedUntil(window));
        Assert.Null(Sub("P1M", "Azure", null).CancelAllowedUntil(window));
        // Configurable: a 168 h portal window has no margin.
        Assert.Equal(purchased.AddDays(7), Sub("P1M", "OnlineServicesNCE", null).CancelAllowedUntil(TimeSpan.FromHours(168)));
        Assert.Equal(TimeSpan.FromHours(24), CancellationWindow.Margin(window));
        Assert.Equal(TimeSpan.Zero, CancellationWindow.Margin(TimeSpan.FromHours(200)));
    }
}
