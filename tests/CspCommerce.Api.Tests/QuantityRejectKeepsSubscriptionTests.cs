using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Marketplace;
using CspCommerce.Api.Operations;
using CspCommerce.Api.Organizations;
using CspCommerce.Api.PartnerCenter;
using CspCommerce.Api.Provisioning;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CspCommerce.Api.Tests;

/// <summary>
/// QTY-REJECT-01: rejecting or withdrawing a license change never touches the subscription it targets (quantity and
/// status stay as they were and nothing is sent to Partner Center); partial syncs never mark subscriptions outside their
/// scope; Partner Center's state wins over a local "cancelled" that Microsoft does not show.
/// </summary>
public sealed class QuantityRejectKeepsSubscriptionTests : IDisposable
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;
    private const string PcId = "5f1c0b1e-6c39-4b8e-9a36-qtyrej000001";

    private readonly Guid _tenant = Guid.NewGuid();
    private readonly TestUser _customerAdmin = TestUser.Customer();
    private readonly TestUser _customerUser = TestUser.Customer();
    private readonly TestUser _operator = TestUser.Operator();
    private readonly SettableTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private ApiFactory _factory = null!;

    public void Dispose() => _factory?.Dispose();

    private const string CancelThresholdKey = "PartnerCenter:Writes:SelfServiceDirectCancellationMaxQuantity";

    private static readonly Dictionary<string, string> NoDirectCancellations = new() { [CancelThresholdKey] = "0" };

    private void Create(bool direct, string mode = "Live", Dictionary<string, string>? extra = null)
    {
        var settings = new Dictionary<string, string>
        {
            ["PartnerCenter:Writes:Mode"] = mode,
            ["PartnerCenter:Writes:AutoProvision"] = "true",
            ["PartnerCenter:Writes:AutoProvisionEnabledAt"] = DateTimeOffset.UtcNow.AddDays(-1).ToString("O"),
            ["PartnerCenter:Writes:TenantAllowlist:0"] = _tenant.ToString(),
            ["PartnerCenter:Writes:PartnerOnRecordAttestationAccepted"] = "true",
            ["PartnerCenter:Writes:SelfServiceDirectExecution"] = direct.ToString(),
            ["PartnerCenter:OnlineSync:SubscriptionIntervalMinutes"] = "15",
        };
        foreach (var (k, v) in extra ?? [])
        {
            settings[k] = v;
        }
        _factory = new ApiFactory { Settings = settings, Clock = _clock };
    }

    private sealed record Seeded(Guid OrgId, Guid SubscriptionId);

    /// <summary>The dev case: one license of a term subscription bought days ago, listed by Partner Center.</summary>
    private async Task<Seeded> SeedAsync(int quantity = 1, string pcId = PcId, Guid? tenant = null, bool listed = true)
    {
        var org = await _factory.SeedOrganizationAsync("QtyReject " + Guid.NewGuid(),
            (_customerAdmin.ObjectId, OrganizationRole.CustomerAdmin), (_customerUser.ObjectId, OrganizationRole.CustomerUser));
        var until = DateTimeOffset.UtcNow.AddDays(5);
        var t = tenant ?? _tenant;
        var id = await _factory.WithDbAsync(async db =>
        {
            (await db.Organizations.SingleAsync(x => x.Id == org.Id)).PartnerCenterTenantId = t;
            if (!await db.CatalogItems.AnyAsync(i => i.PartnerCenterProductId == "CFQ7TTC0LH18"))
            {
                db.CatalogItems.Add(new CatalogItem
                {
                    Sku = "M365-E5NT-" + Guid.NewGuid().ToString("N")[..6],
                    Name = "Microsoft 365 E5 (no Teams) without Audio Conferencing",
                    Category = new ProductCategory { Name = "M365", Slug = "m365-" + Guid.NewGuid().ToString("N")[..6] },
                    Kind = CatalogItemKind.Microsoft365License,
                    CostUsd = 17.28m,
                    DefaultMarginPercent = 25m,
                    IsPublished = true,
                    TermDuration = "P1Y",
                    BillingCycle = "monthly",
                    MinQuantity = 1,
                    MaxQuantity = 300,
                    PartnerCenterProductId = "CFQ7TTC0LH18",
                    PartnerCenterSkuId = "0001",
                    PartnerCenterAvailabilityId = "CFQ7TTC0J1FV",
                });
            }
            var sub = new CustomerSubscription
            {
                OrganizationId = org.Id,
                PartnerCenterSubscriptionId = pcId,
                OfferId = "CFQ7TTC0LH18:0001:CFQ7TTC0J1FV",
                OfferName = "Microsoft 365 E5 (no Teams) without Audio Conferencing",
                FriendlyName = "Microsoft 365 E5 (no Teams) without Audio Conferencing",
                ProductType = "OnlineServicesNCE",
                TermDuration = "P1Y",
                BillingCycle = "monthly",
                Quantity = quantity,
                Status = "active",
                CancellationAllowedUntilDate = until,
                LastSyncedAt = DateTimeOffset.UtcNow.AddMinutes(-30),
            };
            db.CustomerSubscriptions.Add(sub);
            await db.SaveChangesAsync();
            return sub.Id;
        });
        _factory.PartnerCenter.SubscriptionResources[pcId] = FakePartnerCenter.SubscriptionResource(pcId, quantity, until, (quantity, until));
        if (listed)
        {
            var list = _factory.PartnerCenter.Subscriptions.GetOrAdd(t, _ => []);
            list.Add(FakePartnerCenter.Subscription(pcId, "Microsoft 365 E5 (no Teams) without Audio Conferencing", quantity) with
            {
                OfferId = "CFQ7TTC0LH18:0001:CFQ7TTC0J1FV",
                TermDuration = "P1Y",
                CancellationAllowedUntilDate = until,
            });
        }
        return new Seeded(org.Id, id);
    }

    private HttpClient As(TestUser user) => _factory.CreateClientAs(user);

    private async Task<OrderDto> RequestChangeAsync(Seeded seed, int newQuantity, TestUser? user = null)
    {
        var response = await As(user ?? _customerAdmin).PostAsJsonAsync(
            $"/api/v1/organizations/{seed.OrgId}/subscriptions/{seed.SubscriptionId}/quantity-change",
            new SubscriptionQuantityChangeRequest(newQuantity, AcceptPurchaseTerms: true), Json);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<OrderDto>(Json))!;
    }

    private async Task<OrderDto> RequestCancellationAsync(Seeded seed, TestUser? user = null)
    {
        var response = await As(user ?? _customerAdmin).PostAsync($"/api/v1/organizations/{seed.OrgId}/subscriptions/{seed.SubscriptionId}/cancellation", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<OrderDto>(Json))!;
    }

    private async Task<OrderDto> ActAsync(TestUser user, OrderDto order, string action, string? reason = null, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var response = await As(user).PostAsJsonAsync($"/api/v1/organizations/{order.OrganizationId}/orders/{order.Id}/{action}",
            new OrderActionRequest(order.ConcurrencyStamp, reason), Json);
        Assert.Equal(expected, response.StatusCode);
        return expected == HttpStatusCode.OK ? (await response.Content.ReadFromJsonAsync<OrderDto>(Json))! : order;
    }

    private Task<CustomerSubscription> SubscriptionAsync(Guid id) =>
        _factory.WithDbAsync(db => db.CustomerSubscriptions.AsNoTracking().SingleAsync(s => s.Id == id));

    private Task<List<SubscriptionChangeLogEntry>> LogAsync(Guid orgId) =>
        _factory.WithDbAsync(async db => (await db.SubscriptionChangeLog.AsNoTracking().Where(e => e.OrganizationId == orgId).ToListAsync())
            .OrderBy(e => e.OccurredAtMs).ToList());

    private async Task<ProvisioningOperation> WaitForOperationAsync(Guid orderId)
    {
        for (var i = 0; i < 400; i++)
        {
            var op = await _factory.WithDbAsync(db => db.ProvisioningOperations.AsNoTracking().FirstOrDefaultAsync(p => p.OrderId == orderId));
            if (op is not null && op.Status is not (ProvisioningStatus.Pending or ProvisioningStatus.InProgress))
            {
                return op;
            }
            await Task.Delay(50);
        }
        throw new TimeoutException("Provisioning did not finish.");
    }

    /// <summary>Every background reader the dev API runs after a change: reconciler, scheduled sync, the customer's refresh.</summary>
    private async Task RunBackgroundReadsAsync(Seeded seed)
    {
        await _factory.Services.GetRequiredService<PendingChangesReconciler>().RunOnceAsync(default);
        await _factory.Services.GetRequiredService<PendingChangesReconciler>().ConfirmPurchasesAsync(default);
        var scheduler = _factory.Services.GetRequiredService<OnlineSyncScheduler>();
        var runner = _factory.Services.GetRequiredService<SyncRunner>();
        if (await scheduler.TryStartAsync(SyncKind.Subscriptions, default) is { } runId)
        {
            await runner.ExecuteAsync(runId, default);
        }
        var refresh = await As(_customerAdmin).PostAsync($"/api/v1/organizations/{seed.OrgId}/subscriptions/refresh", null);
        Assert.True(refresh.StatusCode is HttpStatusCode.Accepted or HttpStatusCode.TooManyRequests, $"refresh answered {refresh.StatusCode}");
        for (var i = 0; i < 100 && await _factory.WithDbAsync(db => db.SyncRuns.AnyAsync(r => r.Status == SyncStatus.Pending || r.Status == SyncStatus.Running)); i++)
        {
            await Task.Delay(50);
        }
    }

    private async Task AssertUntouchedAsync(Seeded seed, int quantity = 1)
    {
        var sub = await SubscriptionAsync(seed.SubscriptionId);
        Assert.Equal(quantity, sub.Quantity);
        Assert.Equal("active", sub.Status);
        Assert.Null(sub.MissingFromSourceSince);
        Assert.Empty(_factory.PartnerCenter.Writes);
        AssertNoStopWrites();
        // "Mis suscripciones" still lists it as an active subscription with its licenses.
        var list = await As(_customerAdmin).GetFromJsonAsync<JsonArray>($"/api/v1/organizations/{seed.OrgId}/subscriptions", Json);
        var dto = list!.Single(s => s!["id"]!.GetValue<Guid>() == seed.SubscriptionId)!;
        Assert.Equal(quantity, dto["quantity"]!.GetValue<int>());
        Assert.Equal("active", dto["status"]!.GetValue<string>());
        Assert.Null(dto["missingFromSourceSince"]?.GetValue<string>());
    }

    /// <summary>Partner Center never received a write that stops or removes a subscription (or a quantity below 1).</summary>
    private void AssertNoStopWrites()
    {
        foreach (var write in _factory.PartnerCenter.Writes)
        {
            Assert.NotEqual(HttpMethod.Delete, write.Method);
            if (write.Method == HttpMethod.Patch)
            {
                var body = JsonNode.Parse(write.Body!)!;
                Assert.Equal("active", body["status"]?.GetValue<string>());
                Assert.True(body["quantity"]!.GetValue<int>() >= 1);
            }
        }
    }

    /// <summary>
    /// An order exactly as 7dc91dc left it in the database: a one-line license change from "Mis suscripciones" submitted by
    /// the customer admin and waiting for the partner (no change log entry, SelfServiceApproved false, no operations).
    /// </summary>
    private Task<OrderDto> SeedPreMigrationOrderAsync(Seeded seed, int newQuantity, OrderLineKind kind = OrderLineKind.QuantityChange) =>
        _factory.WithDbAsync(async db =>
        {
            var sub = await db.CustomerSubscriptions.SingleAsync(s => s.Id == seed.SubscriptionId);
            var productId = (sub.OfferId ?? "CFQ7TTC0LH18").Split(':')[0];
            var item = await db.CatalogItems.FirstAsync(i => i.PartnerCenterProductId == productId);
            var order = new Order
            {
                OrganizationId = seed.OrgId,
                Number = "ORD-20261111-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant(),
                Status = OrderStatus.PendingPartnerReview,
                SubmittedAt = DateTimeOffset.UtcNow.AddHours(-1),
                SubmittedBy = _customerAdmin.ObjectId,
                CustomerApprovedAt = DateTimeOffset.UtcNow.AddHours(-1),
                CustomerApprovedBy = _customerAdmin.ObjectId,
                TotalUsd = 21.60m,
                CreatedBy = _customerAdmin.ObjectId,
            };
            var line = new OrderLine
            {
                OrderId = order.Id,
                Kind = kind,
                CatalogItemId = item.Id,
                TargetSubscriptionId = sub.Id,
                Quantity = kind == OrderLineKind.Cancellation ? 0 : newQuantity,
                PreviousQuantity = sub.Quantity,
                UnitPriceUsd = 21.60m,
                LineTotalUsd = 21.60m * ((kind == OrderLineKind.Cancellation ? 0 : newQuantity) - sub.Quantity),
            };
            line.SnapshotItem(item);
            order.Lines.Add(line);
            db.Orders.Add(order);
            await db.SaveChangesAsync();
            return (await As(_operator).GetFromJsonAsync<OrderDto>($"/api/v1/organizations/{seed.OrgId}/orders/{order.Id}", Json))!;
        });

    // ---------------------------------------------------------------- the dev case (QTY-GUARD-01)

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PartnerRejectsIncrease_PlacedBeforeTheMigration_KeepsTheSubscription(bool direct)
    {
        Create(direct);
        var seed = await SeedAsync(1);
        var order = await SeedPreMigrationOrderAsync(seed, 2);

        var rejected = await ActAsync(_operator, order, "reject", "No aprobamos este aumento por ahora.");

        Assert.Equal(OrderStatus.Rejected, rejected.Status);
        await AssertUntouchedAsync(seed);
        await RunBackgroundReadsAsync(seed);
        await AssertUntouchedAsync(seed);
        Assert.Empty(await _factory.WithDbAsync(db => db.ProvisioningOperations.Where(p => p.OrderId == order.Id).ToListAsync()));
        AssertRejectedLogged(await LogAsync(seed.OrgId), order.Id, 1, ChangeResult.Rejected);
    }

    /// <summary>
    /// A sync route found while auditing the dev case: at 882d838 the scheduled sync (every 15 min) and "Actualizar" read
    /// the customer's list, where Microsoft may not list a recently bought subscription yet while its GET by ID still answers
    /// it active, and marked it missing ("Inactivas · No encontrada en Microsoft"), which looks like a cancellation.
    /// Nothing is written to Partner Center either way.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PartnerRejects_WhileMicrosoftsListLags_TheSubscriptionStaysActive(bool direct)
    {
        Create(direct);
        var seed = await SeedAsync(1, listed: false);
        _factory.PartnerCenter.Subscriptions[_tenant] = [];
        var order = await SeedPreMigrationOrderAsync(seed, 2);

        await ActAsync(_operator, order, "reject", "No aprobamos este aumento por ahora.");
        await RunBackgroundReadsAsync(seed);

        await AssertUntouchedAsync(seed, 1);
        AssertRejectedLogged(await LogAsync(seed.OrgId), order.Id, 1, ChangeResult.Rejected);
    }

    private const string EmsPcId = "91cb7aae-0000-4000-8000-qtyrej0000e5";

    /// <summary>Adds the Enterprise Mobility + Security E5 subscription (1 license) to the same organization and tenant.</summary>
    private async Task<Seeded> SeedEmsAsync(Seeded org)
    {
        var until = DateTimeOffset.UtcNow.AddDays(5);
        var id = await _factory.WithDbAsync(async db =>
        {
            if (!await db.CatalogItems.AnyAsync(i => i.PartnerCenterProductId == "CFQ7TTC0EMSE5"))
            {
                db.CatalogItems.Add(new CatalogItem
                {
                    Sku = "EMS-E5-" + Guid.NewGuid().ToString("N")[..6],
                    Name = "Enterprise Mobility + Security E5",
                    Category = new ProductCategory { Name = "EMS", Slug = "ems-" + Guid.NewGuid().ToString("N")[..6] },
                    Kind = CatalogItemKind.Microsoft365License,
                    CostUsd = 17.28m,
                    DefaultMarginPercent = 25m,
                    IsPublished = true,
                    TermDuration = "P1Y",
                    BillingCycle = "monthly",
                    MinQuantity = 1,
                    MaxQuantity = 300,
                    PartnerCenterProductId = "CFQ7TTC0EMSE5",
                    PartnerCenterSkuId = "0001",
                    PartnerCenterAvailabilityId = "CFQ7TTC0EMSA",
                });
            }
            var sub = new CustomerSubscription
            {
                OrganizationId = org.OrgId,
                PartnerCenterSubscriptionId = EmsPcId,
                OfferId = "CFQ7TTC0EMSE5:0001:CFQ7TTC0EMSA",
                OfferName = "Enterprise Mobility + Security E5",
                FriendlyName = "Enterprise Mobility + Security E5",
                ProductType = "OnlineServicesNCE",
                TermDuration = "P1Y",
                BillingCycle = "monthly",
                Quantity = 1,
                Status = "active",
                CancellationAllowedUntilDate = until,
                LastSyncedAt = DateTimeOffset.UtcNow.AddMinutes(-30),
            };
            db.CustomerSubscriptions.Add(sub);
            await db.SaveChangesAsync();
            return sub.Id;
        });
        var resource = FakePartnerCenter.SubscriptionResource(EmsPcId, 1, until, (1, until));
        resource["offerId"] = "CFQ7TTC0EMSE5:0001:CFQ7TTC0EMSA";
        _factory.PartnerCenter.SubscriptionResources[EmsPcId] = resource;
        _factory.PartnerCenter.Subscriptions.GetOrAdd(_tenant, _ => []).Add(
            FakePartnerCenter.Subscription(EmsPcId, "Enterprise Mobility + Security E5", 1) with
            {
                OfferId = "CFQ7TTC0EMSE5:0001:CFQ7TTC0EMSA",
                TermDuration = "P1Y",
                CancellationAllowedUntilDate = until,
            });
        return new Seeded(org.OrgId, id);
    }

    /// <summary>
    /// QTY-GUARD-01, the dev case as Alber did it: console → Aprobaciones, "Rechazar…" on the EMS E5 increase (1 → 2) with
    /// a reason. The button posts <c>/orders/{id}/reject</c> with the concurrency stamp read from the partner queue (the same
    /// call OrderActions makes); it shares nothing with "Cancelar pedido" or the subscription's cancellation. The org also
    /// holds the M365 E5 subscription and an old Cancellation order for it still waiting for the partner (earlier tests):
    /// after the rejection and every background reader (reconciler, scheduled sync, refresh, startup recovery, with
    /// AutoProvision on) nothing is written to Partner Center, both subscriptions keep their license, and the old
    /// cancellation is not executed: only the partner's explicit approval could send it.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RejectButtonInApprovals_OnEmsIncrease_LeavesEverySubscriptionAndOldCancellationsAlone(bool direct)
    {
        Create(direct);
        var m365 = await SeedAsync(1);
        var ems = await SeedEmsAsync(m365);
        var oldCancellation = await SeedPreMigrationOrderAsync(m365, 0, OrderLineKind.Cancellation);
        var increase = await SeedPreMigrationOrderAsync(ems, 2);

        // What the Aprobaciones page loads, then the "Rechazar…" form's submit.
        var queue = await As(_operator).GetFromJsonAsync<OrderPage>("/api/v1/orders?status=PendingPartnerReview&pageSize=100", Json);
        var queued = queue!.Items.Single(o => o.Id == increase.Id);
        Assert.Contains(queue.Items, o => o.Id == oldCancellation.Id);
        var rejected = await ActAsync(_operator, queued, "reject", "prueba de cambio");
        Assert.Equal(OrderStatus.Rejected, rejected.Status);

        await RunBackgroundReadsAsync(m365);
        await _factory.WithDbAsync(db => StartupRecovery.RecoverAsync(db, TimeProvider.System, CancellationToken.None, Guid.NewGuid()));
        await RunBackgroundReadsAsync(m365);

        await AssertUntouchedAsync(ems, 1);
        await AssertUntouchedAsync(m365, 1);
        var stale = await _factory.WithDbAsync(db => db.Orders.AsNoTracking().SingleAsync(o => o.Id == oldCancellation.Id));
        Assert.Equal(OrderStatus.PendingPartnerReview, stale.Status);
        Assert.Empty(await _factory.WithDbAsync(db => db.ProvisioningOperations.AsNoTracking()
            .Where(p => p.OrderId == oldCancellation.Id || p.OrderId == increase.Id).ToListAsync()));
        AssertRejectedLogged(await LogAsync(m365.OrgId), increase.Id, 1, ChangeResult.Rejected);
    }

    private static void AssertRejectedLogged(List<SubscriptionChangeLogEntry> log, Guid orderId, int quantity, ChangeResult result)
    {
        var entry = Assert.Single(log, e => e.OrderId == orderId && e.Result == result);
        Assert.Equal((quantity, quantity), (entry.QuantityBefore, entry.QuantityAfter));
        Assert.Equal(("active", "active"), (entry.StatusBefore, entry.StatusAfter));
        Assert.Equal(result == ChangeResult.Rejected ? ChangeLog.RejectedDetail : ChangeLog.WithdrawnDetail, entry.Detail);
        Assert.DoesNotContain(log, e => e.OrderId == orderId &&
            e.Result is ChangeResult.Sent or ChangeResult.Applied or ChangeResult.Succeeded or ChangeResult.Failed);
    }

    // ---------------------------------------------------------------- rejected or withdrawn: never a change

    public static TheoryData<bool, string> Changes => new()
    {
        { false, "increase" }, { false, "decrease" }, { false, "cancel" },
        { true, "increase" }, { true, "decrease" }, { true, "cancel" },
    };

    private async Task<OrderDto> RequestAsync(Seeded seed, string change, TestUser user) => change switch
    {
        "increase" => await RequestChangeAsync(seed, 4, user),
        "decrease" => await RequestChangeAsync(seed, 2, user),
        _ => await RequestCancellationAsync(seed, user),
    };

    [Theory]
    [MemberData(nameof(Changes))]
    public async Task PartnerRejects_AnyChange_KeepsQuantityAndStatus_AndSendsNothing(bool direct, string change)
    {
        Create(direct);
        var seed = await SeedAsync(3);
        // With direct execution the customer admin's request would be applied at once: a pre-migration order (or one a
        // safeguard held) is what reaches the partner's review.
        var order = direct
            ? await SeedPreMigrationOrderAsync(seed, change == "increase" ? 4 : 2, change == "cancel" ? OrderLineKind.Cancellation : OrderLineKind.QuantityChange)
            : await RequestAsync(seed, change, _customerAdmin);
        Assert.Equal(OrderStatus.PendingPartnerReview, order.Status);

        var rejected = await ActAsync(_operator, order, "reject", "El partner no aprueba este cambio.");

        Assert.Equal(OrderStatus.Rejected, rejected.Status);
        await AssertUntouchedAsync(seed, 3);
        await RunBackgroundReadsAsync(seed);
        await AssertUntouchedAsync(seed, 3);
        AssertRejectedLogged(await LogAsync(seed.OrgId), order.Id, 3, ChangeResult.Rejected);
        // The card says the change was rejected; the subscription keeps its 3 licenses and stays active.
        var list = await As(_customerAdmin).GetFromJsonAsync<JsonArray>($"/api/v1/organizations/{seed.OrgId}/subscriptions", Json);
        var card = list!.Single(x => x!["id"]!.GetValue<Guid>() == seed.SubscriptionId)!;
        if (change != "cancel")
        {
            Assert.Equal("Failed", card["quantityChange"]!["state"]!.GetValue<string>());
            Assert.Equal(NceRules.QuantityRejectedCode, card["quantityChange"]!["code"]!.GetValue<string>());
        }
        // A new change can be requested right away (the rejected one is not "pending").
        var again = await As(_customerAdmin).PostAsJsonAsync($"/api/v1/organizations/{seed.OrgId}/subscriptions/{seed.SubscriptionId}/quantity-change",
            new SubscriptionQuantityChangeRequest(5, true), Json);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
    }

    [Theory]
    [MemberData(nameof(Changes))]
    public async Task CustomerAdminRejects_UsersRequest_KeepsTheSubscription(bool direct, string change)
    {
        Create(direct);
        var seed = await SeedAsync(3);
        var order = await RequestAsync(seed, change, _customerUser);
        Assert.Equal(OrderStatus.PendingCustomerApproval, order.Status);

        var rejected = await ActAsync(_customerAdmin, order, "reject", "No necesitamos este cambio ahora.");

        Assert.Equal(OrderStatus.Rejected, rejected.Status);
        await AssertUntouchedAsync(seed, 3);
        AssertRejectedLogged(await LogAsync(seed.OrgId), order.Id, 3, ChangeResult.Rejected);
    }

    [Theory]
    [MemberData(nameof(Changes))]
    public async Task CustomerWithdraws_PendingRequest_KeepsTheSubscription(bool direct, string change)
    {
        Create(direct);
        var seed = await SeedAsync(3);
        // A user's request waits for their admin in both modes; the user withdraws it.
        var order = await RequestAsync(seed, change, _customerUser);

        var withdrawn = await ActAsync(_customerUser, order, "cancel");

        Assert.Equal(OrderStatus.Cancelled, withdrawn.Status);
        await AssertUntouchedAsync(seed, 3);
        AssertRejectedLogged(await LogAsync(seed.OrgId), order.Id, 3, ChangeResult.Withdrawn);
    }

    [Fact]
    public async Task CustomerWithdraws_RequestWaitingForThePartner_KeepsTheSubscription()
    {
        Create(direct: false);
        var seed = await SeedAsync(1);
        var order = await RequestChangeAsync(seed, 2);
        Assert.Equal(OrderStatus.PendingPartnerReview, order.Status);

        var withdrawn = await ActAsync(_customerAdmin, order, "cancel");

        Assert.Equal(OrderStatus.Cancelled, withdrawn.Status);
        await AssertUntouchedAsync(seed, 1);
        await RunBackgroundReadsAsync(seed);
        await AssertUntouchedAsync(seed, 1);
        AssertRejectedLogged(await LogAsync(seed.OrgId), order.Id, 1, ChangeResult.Withdrawn);
    }

    // ---------------------------------------------------------------- the changes that are approved

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Increase_Approved_IsAppliedAsQuantityOnly(bool direct)
    {
        Create(direct);
        var seed = await SeedAsync(1);
        var order = await RequestChangeAsync(seed, 2);
        if (!direct)
        {
            await ActAsync(_operator, order, "partner-approval");
        }
        var op = await WaitForOperationAsync(order.Id);

        Assert.Equal(ProvisioningStatus.Succeeded, op.Status);
        var sub = await SubscriptionAsync(seed.SubscriptionId);
        Assert.Equal((2, "active"), (sub.Quantity, sub.Status));
        var patch = Assert.Single(_factory.PartnerCenter.Writes);
        var body = JsonNode.Parse(patch.Body!)!;
        Assert.Equal((2, "active"), (body["quantity"]!.GetValue<int>(), body["status"]!.GetValue<string>()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Decrease_WithinTheWindow_DownToOne_IsApplied_AndZeroIsRefused(bool direct)
    {
        Create(direct);
        var seed = await SeedAsync(3);
        var zero = await As(_customerAdmin).PostAsJsonAsync($"/api/v1/organizations/{seed.OrgId}/subscriptions/{seed.SubscriptionId}/quantity-change",
            new SubscriptionQuantityChangeRequest(0, true), Json);
        Assert.Equal(HttpStatusCode.BadRequest, zero.StatusCode);
        Assert.Equal(NceRules.QuantityBelowMinimumCode, (await zero.Content.ReadFromJsonAsync<JsonObject>(Json))!["code"]!.GetValue<string>());

        var order = await RequestChangeAsync(seed, 1);
        if (!direct)
        {
            await ActAsync(_operator, order, "partner-approval");
        }
        Assert.Equal(ProvisioningStatus.Succeeded, (await WaitForOperationAsync(order.Id)).Status);
        var sub = await SubscriptionAsync(seed.SubscriptionId);
        Assert.Equal((1, "active"), (sub.Quantity, sub.Status));
        var body = JsonNode.Parse(Assert.Single(_factory.PartnerCenter.Writes).Body!)!;
        Assert.Equal((1, "active"), (body["quantity"]!.GetValue<int>(), body["status"]!.GetValue<string>()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancellation_Approved_IsTheOnlyWayToDelete(bool direct)
    {
        // PROV-AUTO-03: threshold 0 turns direct cancellations off (QTY-REJECT-01's behaviour).
        Create(direct, extra: NoDirectCancellations);
        var seed = await SeedAsync(1);
        var order = await RequestCancellationAsync(seed);
        // With direct cancellations off, the customer's own confirmation never cancels: it waits for the partner.
        Assert.Equal(OrderStatus.PendingPartnerReview, order.Status);
        Assert.False(order.SelfServiceApproved);
        Assert.Equal(direct ? ProvisioningErrorCodes.CancellationNeedsPartnerApproval : null, order.SelfServiceHoldCode);
        Assert.Empty(_factory.PartnerCenter.Writes);
        await RunBackgroundReadsAsync(seed);
        Assert.Empty(_factory.PartnerCenter.Writes);
        Assert.Equal("active", (await SubscriptionAsync(seed.SubscriptionId)).Status);
        await ActAsync(_operator, (await As(_operator).GetFromJsonAsync<OrderDto>($"/api/v1/organizations/{seed.OrgId}/orders/{order.Id}", Json))!,
            "partner-approval");
        Assert.Equal(ProvisioningStatus.Succeeded, (await WaitForOperationAsync(order.Id)).Status);
        Assert.Equal("deleted", (await SubscriptionAsync(seed.SubscriptionId)).Status);
        var body = JsonNode.Parse(Assert.Single(_factory.PartnerCenter.Writes).Body!)!;
        Assert.Equal(("deleted", 1), (body["status"]!.GetValue<string>(), body["quantity"]!.GetValue<int>()));
    }

    /// <summary>
    /// QTY-GUARD-01: an approved cancellation of the EMS E5 row whose Partner Center ID actually answers a different product
    /// (a drifted or wrong mapping) is refused before the PATCH: the M365 E5 behind that ID is never deleted.
    /// </summary>
    [Fact]
    public async Task ApprovedCancellation_WhoseIdAnswersAnotherProduct_IsRefusedByTheTargetGuard()
    {
        Create(direct: false);
        var m365 = await SeedAsync(1);
        var ems = await SeedEmsAsync(m365);
        // The EMS row points at the M365 E5's Partner Center ID.
        await _factory.WithDbAsync(async db =>
        {
            (await db.CustomerSubscriptions.SingleAsync(s => s.Id == ems.SubscriptionId)).PartnerCenterSubscriptionId = PcId + "-x";
            return await db.SaveChangesAsync();
        });
        _factory.PartnerCenter.SubscriptionResources[PcId + "-x"] = _factory.PartnerCenter.SubscriptionResources[PcId].DeepClone().AsObject();
        _factory.PartnerCenter.SubscriptionResources[PcId + "-x"]["id"] = PcId + "-x";
        var order = await RequestCancellationAsync(ems);
        await ActAsync(_operator, (await As(_operator).GetFromJsonAsync<OrderDto>($"/api/v1/organizations/{ems.OrgId}/orders/{order.Id}", Json))!,
            "partner-approval");

        var op = await WaitForOperationAsync(order.Id);
        Assert.Equal(ProvisioningStatus.Failed, op.Status);
        Assert.StartsWith(ProvisioningWriteGuard.Code, op.Error);
        Assert.Empty(_factory.PartnerCenter.Writes);
        Assert.Equal("active", (await SubscriptionAsync(ems.SubscriptionId)).Status);
        Assert.Equal("active", (await SubscriptionAsync(m365.SubscriptionId)).Status);
    }

    [Fact]
    public void TargetGuard_RefusesAnotherOrganizationsRow_AMismatchedId_AndAPlaceholder()
    {
        var orgId = Guid.NewGuid();
        var sub = new CustomerSubscription { OrganizationId = orgId, PartnerCenterSubscriptionId = PcId, OfferId = "CFQ7TTC0LH18:0001:CFQ7TTC0J1FV" };
        var line = new OrderLine { Kind = OrderLineKind.Cancellation, TargetSubscriptionId = sub.Id };
        var op = new ProvisioningOperation { OrganizationId = orgId, Kind = OrderLineKind.Cancellation, OrderLineId = line.Id };
        var resource = FakePartnerCenter.SubscriptionResource(PcId, 1, null);

        Assert.Null(ProvisioningWriteGuard.CheckTarget(op, line, sub, resource));
        Assert.NotNull(ProvisioningWriteGuard.CheckTarget(new ProvisioningOperation { OrganizationId = Guid.NewGuid() }, line, sub, resource));
        Assert.NotNull(ProvisioningWriteGuard.CheckTarget(op, new OrderLine { TargetSubscriptionId = Guid.NewGuid() }, sub, resource));
        Assert.NotNull(ProvisioningWriteGuard.CheckTarget(op, line, sub, FakePartnerCenter.SubscriptionResource("other-id", 1, null)));
        var otherProduct = FakePartnerCenter.SubscriptionResource(PcId, 1, null);
        otherProduct["offerId"] = "CFQ7TTC0EMSE5:0001:CFQ7TTC0EMSA";
        Assert.NotNull(ProvisioningWriteGuard.CheckTarget(op, line, sub, otherProduct));
        sub.PartnerCenterSubscriptionId = CustomerSubscription.PlaceholderIdPrefix + "x";
        Assert.NotNull(ProvisioningWriteGuard.CheckTarget(op, line, sub, resource));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, ProvisioningStatus.Failed)]
    [InlineData(HttpStatusCode.Conflict, ProvisioningStatus.Failed)]
    [InlineData(HttpStatusCode.BadGateway, ProvisioningStatus.NeedsReconciliation)]
    [InlineData(HttpStatusCode.ServiceUnavailable, ProvisioningStatus.NeedsReconciliation)]
    public async Task PartnerCenterRefusesThePatch_TheSubscriptionKeepsItsLicenses(HttpStatusCode failure, ProvisioningStatus expected)
    {
        Create(direct: false);
        var seed = await SeedAsync(1);
        _factory.PartnerCenter.PatchFailureStatus = failure;
        var order = await RequestChangeAsync(seed, 2);
        await ActAsync(_operator, order, "partner-approval");

        Assert.Equal(expected, (await WaitForOperationAsync(order.Id)).Status);
        var sub = await SubscriptionAsync(seed.SubscriptionId);
        Assert.Equal((1, "active"), (sub.Quantity, sub.Status));
        Assert.Null(sub.MissingFromSourceSince);
        _factory.PartnerCenter.PatchFailureStatus = null;
        await RunBackgroundReadsAsync(seed);
        sub = await SubscriptionAsync(seed.SubscriptionId);
        Assert.Equal((1, "active"), (sub.Quantity, sub.Status));
    }

    [Fact]
    public async Task Patch202_KeepsTheCurrentLicensesUntilMicrosoftShowsTheChange()
    {
        Create(direct: true);
        var seed = await SeedAsync(1);
        _factory.PartnerCenter.PatchReturnsAccepted = true;
        _factory.PartnerCenter.AcceptedPatchVisibleAfterReads = 5;
        var order = await RequestChangeAsync(seed, 2);

        Assert.Equal(ProvisioningStatus.Accepted, (await WaitForOperationAsync(order.Id)).Status);
        var sub = await SubscriptionAsync(seed.SubscriptionId);
        Assert.Equal((1, "active"), (sub.Quantity, sub.Status));

        _factory.PartnerCenter.CompleteAcceptedPatches();
        _clock.Now = _clock.Now.AddMinutes(5);
        await _factory.Services.GetRequiredService<PendingChangesReconciler>().RunOnceAsync(default);
        sub = await SubscriptionAsync(seed.SubscriptionId);
        Assert.Equal((2, "active"), (sub.Quantity, sub.Status));
    }

    [Fact]
    public async Task PreMigrationOrder_ApprovedByThePartner_IsAppliedAsAnIncrease()
    {
        Create(direct: true);
        var seed = await SeedAsync(1);
        var order = await SeedPreMigrationOrderAsync(seed, 2);

        await ActAsync(_operator, order, "partner-approval");

        var op = await WaitForOperationAsync(order.Id);
        Assert.Equal((ProvisioningStatus.Succeeded, OrderLineKind.QuantityChange, ProvisioningTrigger.AutoOnApproval), (op.Status, op.Kind, op.Trigger));
        var sub = await SubscriptionAsync(seed.SubscriptionId);
        Assert.Equal((2, "active"), (sub.Quantity, sub.Status));
    }

    // ---------------------------------------------------------------- hard guards in provisioning

    [Theory]
    [InlineData(OrderStatus.Rejected)]
    [InlineData(OrderStatus.Cancelled)]
    [InlineData(OrderStatus.PendingPartnerReview)]
    public async Task OperationsOfAnOrderThatIsNotApproved_NeverReachPartnerCenter(OrderStatus status)
    {
        Create(direct: false);
        var seed = await SeedAsync(1);
        var order = await SeedPreMigrationOrderAsync(seed, 2);
        await _factory.WithDbAsync(async db =>
        {
            var o = await db.Orders.Include(x => x.Lines).SingleAsync(x => x.Id == order.Id);
            o.Status = status;
            db.ProvisioningOperations.Add(new ProvisioningOperation
            {
                OrderId = o.Id,
                OrderLineId = o.Lines[0].Id,
                OrganizationId = o.OrganizationId,
                Kind = OrderLineKind.QuantityChange,
                Mode = ProvisioningMode.Live,
                RequestedBy = _operator.ObjectId,
            });
            return await db.SaveChangesAsync();
        });

        await RunProvisioningAsync(order.Id);

        var op = await _factory.WithDbAsync(db => db.ProvisioningOperations.AsNoTracking().SingleAsync(p => p.OrderId == order.Id));
        Assert.Equal(ProvisioningStatus.Failed, op.Status);
        Assert.StartsWith(ProvisioningWriteGuard.Code, op.Error);
        await AssertUntouchedAsync(seed, 1);
    }

    [Fact]
    public async Task CancellationOperation_OnAQuantityChangeLine_IsRefused()
    {
        Create(direct: false);
        var seed = await SeedAsync(1);
        var order = await SeedPreMigrationOrderAsync(seed, 2);
        await _factory.WithDbAsync(async db =>
        {
            var o = await db.Orders.Include(x => x.Lines).SingleAsync(x => x.Id == order.Id);
            o.Status = OrderStatus.Provisioning;
            o.PartnerReviewedAt = DateTimeOffset.UtcNow;
            o.PartnerReviewedBy = _operator.ObjectId;
            db.ProvisioningOperations.Add(new ProvisioningOperation
            {
                OrderId = o.Id,
                OrderLineId = o.Lines[0].Id,
                OrganizationId = o.OrganizationId,
                Kind = OrderLineKind.Cancellation,
                Mode = ProvisioningMode.Live,
                RequestedBy = _operator.ObjectId,
            });
            return await db.SaveChangesAsync();
        });

        await RunProvisioningAsync(order.Id);

        var op = await _factory.WithDbAsync(db => db.ProvisioningOperations.AsNoTracking().SingleAsync(p => p.OrderId == order.Id));
        Assert.Equal(ProvisioningStatus.Failed, op.Status);
        Assert.StartsWith(ProvisioningWriteGuard.Code, op.Error);
        await AssertUntouchedAsync(seed, 1);
    }

    [Fact]
    public async Task QuantityChangeLine_WithQuantityZero_IsNeverSent()
    {
        Create(direct: false);
        var seed = await SeedAsync(1);
        var order = await SeedPreMigrationOrderAsync(seed, 0);
        await ActAsync(_operator, order, "partner-approval");

        var op = await WaitForOperationAsync(order.Id);
        Assert.Equal(ProvisioningStatus.Failed, op.Status);
        await AssertUntouchedAsync(seed, 1);
    }

    private async Task RunProvisioningAsync(Guid orderId)
    {
        using var scope = _factory.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<ProvisioningService>();
        await _factory.WithDbAsync(async db =>
        {
            await service.RunAsync(db, orderId, ProvisioningMode.Live, default);
            return 0;
        });
    }

    [Theory]
    [InlineData(0, "active", "QuantityChange", false)]
    [InlineData(-1, "active", "QuantityChange", false)]
    [InlineData(2, "deleted", "QuantityChange", false)]
    [InlineData(2, "suspended", "QuantityChange", false)]
    [InlineData(2, "active", "QuantityChange", true)]
    [InlineData(1, "deleted", "Cancellation", true)]
    [InlineData(1, "suspended", "Cancellation", false)]
    [InlineData(0, "deleted", "Cancellation", false)]
    public void WriteGuard_OnlyAllowsQuantityAtLeastOne_OrAnExplicitCancellation(int quantity, string status, string kind, bool allowed)
    {
        var line = new OrderLine { Kind = Enum.Parse<OrderLineKind>(kind), Quantity = kind == "Cancellation" ? 0 : quantity, PreviousQuantity = 1 };
        var body = new JsonObject { ["quantity"] = quantity, ["status"] = status };
        Assert.Equal(allowed, ProvisioningWriteGuard.CheckPatch(line, "active", 1, body) is null);
    }

    // ---------------------------------------------------------------- syncs: Microsoft's answer wins, never absence

    [Fact]
    public async Task NotListed_ButReadableById_StaysActive()
    {
        Create(direct: false);
        var seed = await SeedAsync(1, listed: false);
        _factory.PartnerCenter.Subscriptions[_tenant] = [];

        await RunBackgroundReadsAsync(seed);

        await AssertUntouchedAsync(seed, 1);
        Assert.DoesNotContain(await LogAsync(seed.OrgId), e => e.ResultCode == ChangeLog.MissingCode);
    }

    [Fact]
    public async Task LocallyCancelledOrMissing_ButActiveInPartnerCenter_IsRestored()
    {
        Create(direct: false);
        var seed = await SeedAsync(1, listed: false);
        _factory.PartnerCenter.Subscriptions[_tenant] = [];
        await _factory.WithDbAsync(async db =>
        {
            var sub = await db.CustomerSubscriptions.SingleAsync(s => s.Id == seed.SubscriptionId);
            sub.Status = "deleted";
            sub.Quantity = 0;
            sub.MissingFromSourceSince = DateTimeOffset.UtcNow.AddHours(-1);
            return await db.SaveChangesAsync();
        });

        await RunBackgroundReadsAsync(seed);

        await AssertUntouchedAsync(seed, 1);
    }

    [Fact]
    public async Task LocallyCancelled_ButListedActive_IsRestoredByTheListSync()
    {
        Create(direct: false);
        var seed = await SeedAsync(1);
        await _factory.WithDbAsync(async db =>
        {
            var sub = await db.CustomerSubscriptions.SingleAsync(s => s.Id == seed.SubscriptionId);
            sub.Status = "deleted";
            return await db.SaveChangesAsync();
        });

        await RunBackgroundReadsAsync(seed);

        await AssertUntouchedAsync(seed, 1);
    }

    [Fact]
    public async Task GoneFromPartnerCenter_404_IsMarkedMissing_AndLogged()
    {
        Create(direct: false);
        var seed = await SeedAsync(1, listed: false);
        _factory.PartnerCenter.Subscriptions[_tenant] = [];
        _factory.PartnerCenter.SubscriptionResources.TryRemove(PcId, out _);

        await RunBackgroundReadsAsync(seed);

        var sub = await SubscriptionAsync(seed.SubscriptionId);
        Assert.NotNull(sub.MissingFromSourceSince);
        Assert.Equal((1, "active"), (sub.Quantity, sub.Status));
        var missing = Assert.Single(await LogAsync(seed.OrgId), e => e.ResultCode == ChangeLog.MissingCode && e.SubscriptionId == seed.SubscriptionId);
        // CHANGELOG-APPLIED-01: "not found" is its own kind of row, never a cancellation the platform executed.
        Assert.Equal((ChangeAction.StatusChange, ChangeResult.Detected, "missing"), (missing.Action, missing.Result, missing.StatusAfter));
        Assert.StartsWith("No encontrada en Microsoft", missing.Detail);
    }

    [Fact]
    public async Task NotListed_AndTheReadFails_IsLeftUnchanged()
    {
        Create(direct: false);
        var seed = await SeedAsync(1, listed: false);
        _factory.PartnerCenter.Subscriptions[_tenant] = [];
        _factory.PartnerCenter.SubscriptionResources.TryRemove(PcId, out _);
        // Every read of this subscription answers 500.
        _factory.PartnerCenter.FailingSubscriptionReads[PcId] = true;

        await RunBackgroundReadsAsync(seed);

        var sub = await SubscriptionAsync(seed.SubscriptionId);
        Assert.Null(sub.MissingFromSourceSince);
        Assert.Equal((1, "active"), (sub.Quantity, sub.Status));
    }

    [Fact]
    public async Task CustomerRefresh_NeverTouchesAnotherOrganizationsSubscriptions()
    {
        Create(direct: false);
        var mine = await SeedAsync(1);
        var otherTenant = Guid.NewGuid();
        var other = await SeedAsync(1, "other-sub-1", otherTenant, listed: false);
        // Partner Center would not even know the other one: a full sync would mark it missing, a partial one must not look.
        _factory.PartnerCenter.SubscriptionResources.TryRemove("other-sub-1", out _);

        var refresh = await As(_customerAdmin).PostAsync($"/api/v1/organizations/{mine.OrgId}/subscriptions/refresh", null);
        Assert.Equal(HttpStatusCode.Accepted, refresh.StatusCode);
        for (var i = 0; i < 100 && await _factory.WithDbAsync(db => db.SyncRuns.AnyAsync(r => r.Status == SyncStatus.Pending || r.Status == SyncStatus.Running)); i++)
        {
            await Task.Delay(50);
        }

        var untouched = await SubscriptionAsync(other.SubscriptionId);
        Assert.Null(untouched.MissingFromSourceSince);
        Assert.Equal((1, "active"), (untouched.Quantity, untouched.Status));
        Assert.DoesNotContain(_factory.PartnerCenter.Requests, r => r.PathAndQuery.Contains(otherTenant.ToString(), StringComparison.OrdinalIgnoreCase));
    }
    [Fact]
    public async Task CartSubmission_WithACancellationLine_UnderDirectExecution_WaitsForThePartner()
    {
        Create(direct: true, extra: NoDirectCancellations);
        var seed = await SeedAsync(1);
        // A cancellation left in the cart (7dc91dc's "Agregar cancelación al carrito") submitted later by the customer admin.
        var draft = await As(_customerAdmin).PostAsJsonAsync($"/api/v1/organizations/{seed.OrgId}/orders", new { }, Json);
        Assert.True(draft.IsSuccessStatusCode, $"draft {draft.StatusCode}");
        var created = (await draft.Content.ReadFromJsonAsync<OrderDto>(Json))!;
        var added = await As(_customerAdmin).PostAsJsonAsync($"/api/v1/organizations/{seed.OrgId}/orders/{created.Id}/lines",
            new AddOrderLineRequest(null, null, seed.SubscriptionId, null, Cancel: true), Json);
        Assert.Equal(HttpStatusCode.OK, added.StatusCode);
        var withLine = (await added.Content.ReadFromJsonAsync<OrderDto>(Json))!;

        var submitted = await ActAsync(_customerAdmin, withLine, "submit");

        Assert.Equal(OrderStatus.PendingPartnerReview, submitted.Status);
        Assert.Equal(ProvisioningErrorCodes.CancellationNeedsPartnerApproval, submitted.SelfServiceHoldCode);
        await AssertUntouchedAsync(seed, 1);
    }

    [Theory]
    [InlineData(1, "0")] // direct cancellations off
    [InlineData(101, "100")] // PROV-AUTO-03: above the threshold
    public async Task SelfServiceApprovedCancellation_WithoutThePartner_IsRefusedByTheWriteGuard(int quantity, string threshold)
    {
        Create(direct: true, extra: new() { [CancelThresholdKey] = threshold });
        var seed = await SeedAsync(quantity);
        var order = await SeedPreMigrationOrderAsync(seed, 0, OrderLineKind.Cancellation);
        await _factory.WithDbAsync(async db =>
        {
            var o = await db.Orders.Include(x => x.Lines).SingleAsync(x => x.Id == order.Id);
            // As if direct execution had approved it (what 882d838 allowed): no partner reviewer.
            o.Status = OrderStatus.Provisioning;
            o.SelfServiceApproved = true;
            o.PartnerReviewedAt = DateTimeOffset.UtcNow;
            o.PartnerReviewedBy = null;
            db.ProvisioningOperations.Add(new ProvisioningOperation
            {
                OrderId = o.Id,
                OrderLineId = o.Lines[0].Id,
                OrganizationId = o.OrganizationId,
                Kind = OrderLineKind.Cancellation,
                Mode = ProvisioningMode.Live,
                RequestedBy = _customerAdmin.ObjectId,
                Trigger = ProvisioningTrigger.SelfService,
            });
            return await db.SaveChangesAsync();
        });

        await RunProvisioningAsync(order.Id);

        var op = await _factory.WithDbAsync(db => db.ProvisioningOperations.AsNoTracking().SingleAsync(p => p.OrderId == order.Id));
        Assert.Equal(ProvisioningStatus.Failed, op.Status);
        Assert.StartsWith(ProvisioningWriteGuard.Code, op.Error);
        await AssertUntouchedAsync(seed, quantity);
    }

    // ---------------------------------------------------------------- PROV-AUTO-03: direct cancellation up to a threshold

    [Fact]
    public async Task DirectCancellation_At100Licenses_IsAppliedAtOnce()
    {
        Create(direct: true); // default threshold: 100
        var seed = await SeedAsync(100);
        var order = await RequestCancellationAsync(seed);

        Assert.True(order.SelfServiceApproved);
        Assert.Equal(OrderStatus.Provisioning, order.Status);
        Assert.Null(order.SelfServiceHoldCode);
        Assert.Null(order.PartnerReviewedBy);
        var op = await WaitForOperationAsync(order.Id);
        Assert.Equal((ProvisioningStatus.Succeeded, ProvisioningTrigger.SelfService), (op.Status, op.Trigger));
        Assert.Equal("deleted", (await SubscriptionAsync(seed.SubscriptionId)).Status);
        var body = JsonNode.Parse(Assert.Single(_factory.PartnerCenter.Writes).Body!)!;
        Assert.Equal(("deleted", 100), (body["status"]!.GetValue<string>(), body["quantity"]!.GetValue<int>()));
        // The customer's status endpoint tells the portal the threshold, so it can say what will happen before confirming.
        var status = (await As(_customerAdmin).GetFromJsonAsync<SubscriptionSyncStatusDto>($"/api/v1/organizations/{seed.OrgId}/subscriptions/sync-status", Json))!;
        Assert.Equal((true, 100), (status.SelfServiceDirect, status.SelfServiceCancelMaxQuantity));
    }

    [Fact]
    public async Task DirectCancellation_At101Licenses_NeedsThePartnersApproval()
    {
        Create(direct: true);
        var seed = await SeedAsync(101);
        var order = await RequestCancellationAsync(seed);

        Assert.False(order.SelfServiceApproved);
        Assert.Equal((OrderStatus.PendingPartnerReview, ProvisioningErrorCodes.CancellationNeedsPartnerApproval), (order.Status, order.SelfServiceHoldCode));
        Assert.Empty(_factory.PartnerCenter.Writes);
        await AssertUntouchedAsync(seed, 101);
        // The partner's approval then applies it (automatic provisioning on approval).
        await ActAsync(_operator, (await As(_operator).GetFromJsonAsync<OrderDto>($"/api/v1/organizations/{seed.OrgId}/orders/{order.Id}", Json))!,
            "partner-approval");
        Assert.Equal(ProvisioningStatus.Succeeded, (await WaitForOperationAsync(order.Id)).Status);
        Assert.Equal("deleted", (await SubscriptionAsync(seed.SubscriptionId)).Status);
    }

    [Fact]
    public async Task DirectCancellation_Threshold_IsConfigurable_AndACustomerUserStillNeedsTheirAdmin()
    {
        Create(direct: true, extra: new() { [CancelThresholdKey] = "5" });
        var held = await SeedAsync(6);
        var heldOrder = await RequestCancellationAsync(held);
        Assert.Equal((OrderStatus.PendingPartnerReview, ProvisioningErrorCodes.CancellationNeedsPartnerApproval), (heldOrder.Status, heldOrder.SelfServiceHoldCode));

        _factory.Dispose();

        Create(direct: true, extra: new() { [CancelThresholdKey] = "5" });
        var seed = await SeedAsync(5);
        var order = await RequestCancellationAsync(seed, _customerUser);
        Assert.Equal(OrderStatus.PendingCustomerApproval, order.Status);
        Assert.Empty(_factory.PartnerCenter.Writes);
        var approved = await ActAsync(_customerAdmin, order, "customer-approval");
        Assert.True(approved.SelfServiceApproved);
        Assert.Equal(ProvisioningStatus.Succeeded, (await WaitForOperationAsync(order.Id)).Status);
        Assert.Equal("deleted", (await SubscriptionAsync(seed.SubscriptionId)).Status);
    }
}
