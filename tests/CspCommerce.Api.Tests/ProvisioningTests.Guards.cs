using System.Net;
using System.Net.Http.Json;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Marketplace;
using CspCommerce.Api.Operations;
using CspCommerce.Api.PartnerCenter;
using CspCommerce.Api.Provisioning;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CspCommerce.Api.Tests;

/// <summary>
/// PROV-AUTO-02: guards against re-provisioning. Runs on SQLite locally and on PostgreSQL (real migrations, RLS) in the
/// api-postgres CI job. Nothing here reaches Microsoft: Partner Center is the in-memory simulator.
/// </summary>
public sealed partial class ProvisioningTests
{
    private async Task<OrderDto> SubmittedOrderAsync(Guid orgId, params AddOrderLineRequest[] lines)
    {
        var customer = _factory.CreateClientAs(_customerAdmin);
        var order = (await (await customer.PostAsync($"/api/v1/organizations/{orgId}/orders", null)).Content.ReadFromJsonAsync<OrderDto>(Json))!;
        foreach (var line in lines)
        {
            order = (await (await customer.PostAsJsonAsync($"/api/v1/organizations/{orgId}/orders/{order.Id}/lines", line, Json)).Content.ReadFromJsonAsync<OrderDto>(Json))!;
        }
        var submitted = await customer.PostAsJsonAsync($"/api/v1/organizations/{orgId}/orders/{order.Id}/submit", new OrderActionRequest(order.ConcurrencyStamp, null, true), Json);
        Assert.Equal(HttpStatusCode.OK, submitted.StatusCode);
        return (await submitted.Content.ReadFromJsonAsync<OrderDto>(Json))!;
    }

    private Task<HttpResponseMessage> PartnerApproveAsync(OrderDto order) =>
        _factory.CreateClientAs(_operator).PostAsJsonAsync(
            $"/api/v1/organizations/{order.OrganizationId}/orders/{order.Id}/partner-approval", new OrderActionRequest(order.ConcurrencyStamp, null, true), Json);

    /// <summary>Back-dates when the order was placed without touching its concurrency stamp.</summary>
    private Task BackdateSubmissionAsync(OrderDto order, DateTimeOffset submittedAt) =>
        _factory.WithDbAsync(db => db.Orders.Where(o => o.Id == order.Id).ExecuteUpdateAsync(u => u.SetProperty(o => o.SubmittedAt, submittedAt)));

    private Task<List<ProvisioningOperation>> OperationsAsync(OrderDto order) =>
        _factory.WithDbAsync(db => db.ProvisioningOperations.AsNoTracking().Where(p => p.OrderId == order.Id).ToListAsync());

    private int CartCreations => _factory.PartnerCenter.Writes.Count(w => w.Method == HttpMethod.Post && w.PathAndQuery.EndsWith("/carts"));

    private int Checkouts => _factory.PartnerCenter.CheckoutCounts.Values.Sum();

    private Task RecoverAsync() =>
        _factory.WithDbAsync(db => StartupRecovery.RecoverAsync(db, TimeProvider.System, CancellationToken.None, Guid.NewGuid()));

    // ---- (a) only the approval transition with AutoProvision on; activating the flag never sweeps ----

    [Fact]
    public async Task Guard_ActivatingAutoProvision_NeverSweepsOrdersApprovedBefore()
    {
        Create("Live");
        var seed = await SeedAsync();
        var order = await ApprovedOrderAsync(seed.OrgId, new AddOrderLineRequest(seed.ItemId, 1, null, null));
        Assert.Equal(OrderStatus.Approved, order.Status);

        // Let the first host (flag off) finish its own start-up sync first: it forgets the activation, and on a busy
        // runner it could otherwise do so after the second host recorded it (both hosts share this test's database).
        var startupSync = _factory.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>()
            .OfType<AutoProvisionActivationService>().Single().ExecuteTask;
        if (startupSync is not null)
        {
            await startupSync.WaitAsync(TimeSpan.FromSeconds(60));
        }

        // The API restarts with AutoProvision on (no explicit activation time: it records its own).
        using var enabled = _factory.WithWebHostBuilder(b => b.UseSetting("PartnerCenter:Writes:AutoProvision", "true"));
        var client = enabled.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, _operator.ObjectId.ToString());
        client.DefaultRequestHeaders.Add(TestAuthHandler.RolesHeader, string.Join(',', _operator.Roles));
        await RecoverAsync();
        DateTimeOffset? activatedAt = null;
        for (var i = 0; i < 600 && activatedAt is null; i++)
        {
            activatedAt = await _factory.WithDbAsync(db => db.FeatureActivations.Where(f => f.Key == AutoProvisionActivation.Key).Select(f => (DateTimeOffset?)f.ActivatedAt).FirstOrDefaultAsync());
            await Task.Delay(50);
        }

        Assert.NotNull(activatedAt);
        Assert.Equal(OrderStatus.Approved, (await ReloadAsync(order)).Status);
        Assert.Empty(await OperationsAsync(order));
        Assert.Empty(_factory.PartnerCenter.Writes);
        var readiness = (await client.GetFromJsonAsync<ProvisioningReadinessDto>(
            $"/api/v1/organizations/{order.OrganizationId}/orders/{order.Id}/provisioning/readiness", Json))!;
        Assert.False(readiness.Automatic);
        Assert.Equal(ProvisioningErrorCodes.AutoOrderPredatesActivation, readiness.BlockedCode);

        // Turning the flag off forgets the activation, so turning it on again starts a new cutoff.
        using var disabled = _factory.WithWebHostBuilder(b => b.UseSetting("PartnerCenter:Writes:AutoProvision", "false"));
        disabled.CreateClient();
        var gone = false;
        for (var i = 0; i < 600 && !gone; i++)
        {
            gone = !await _factory.WithDbAsync(db => db.FeatureActivations.AnyAsync(f => f.Key == AutoProvisionActivation.Key));
            await Task.Delay(50);
        }
        Assert.True(gone);
    }

    [Fact]
    public async Task Guard_OrderPlacedBeforeActivation_IsApprovedButNotProvisioned()
    {
        Create("Live", autoProvision: true);
        var seed = await SeedAsync();
        var order = await SubmittedOrderAsync(seed.OrgId, new AddOrderLineRequest(seed.ItemId, 1, null, null));
        await BackdateSubmissionAsync(order, DateTimeOffset.UtcNow.AddHours(-2));

        var approved = await PartnerApproveAsync(order);

        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        Assert.Equal(OrderStatus.Approved, (await approved.Content.ReadFromJsonAsync<OrderDto>(Json))!.Status);
        await Task.Delay(200);
        Assert.Empty(await OperationsAsync(order));
        Assert.Empty(_factory.PartnerCenter.Writes);
        Assert.Equal(ProvisioningErrorCodes.AutoOrderPredatesActivation, (await ReadinessAsync(order)).BlockedCode);
        // A platform admin can still provision it explicitly.
        Assert.Equal(HttpStatusCode.Accepted, (await ProvisionAsync(order, dryRun: false)).StatusCode);
        Assert.Equal(ProvisioningStatus.Succeeded, (await WaitForOperationsAsync(order, 1)).Single().Status);
    }

    [Fact]
    public async Task Guard_WithoutConfiguredActivation_FirstApprovalRecordsItAndRefusesOlderOrders()
    {
        Create("Live", autoProvision: true, configure: s => s.Remove("PartnerCenter:Writes:AutoProvisionEnabledAt"));
        var seed = await SeedAsync();
        // Simulates an order placed before the API started with the flag on.
        var order = await SubmittedOrderAsync(seed.OrgId, new AddOrderLineRequest(seed.ItemId, 1, null, null));
        await BackdateSubmissionAsync(order, DateTimeOffset.UtcNow.AddMinutes(-30));

        Assert.Equal(HttpStatusCode.OK, (await PartnerApproveAsync(order)).StatusCode);

        Assert.Equal(OrderStatus.Approved, (await ReloadAsync(order)).Status);
        Assert.Empty(_factory.PartnerCenter.Writes);
        Assert.True(await _factory.WithDbAsync(db => db.FeatureActivations.AnyAsync(f => f.Key == AutoProvisionActivation.Key)));

        // A new order placed after the activation is provisioned automatically.
        var fresh = await SubmittedOrderAsync(seed.OrgId, new AddOrderLineRequest(seed.ItemId, 2, null, null));
        await BackdateSubmissionAsync(fresh, DateTimeOffset.UtcNow.AddMinutes(10));
        Assert.Equal(HttpStatusCode.OK, (await PartnerApproveAsync(fresh)).StatusCode);
        Assert.Equal(ProvisioningStatus.Succeeded, (await WaitForOperationsAsync(fresh, 1)).Single().Status);
    }

    // ---- (d) orders older than the configurable window ----

    [Fact]
    public async Task Guard_OrderOlderThanTheWindow_IsNotAutoProvisioned_WithAStableCode()
    {
        Create("Live", autoProvision: true, configure: s =>
        {
            s["PartnerCenter:Writes:AutoProvisionEnabledAt"] = DateTimeOffset.UtcNow.AddDays(-30).ToString("O");
            s["PartnerCenter:Writes:AutoProvisionMaxOrderAgeHours"] = "24";
        });
        var seed = await SeedAsync();
        var old = await SubmittedOrderAsync(seed.OrgId, new AddOrderLineRequest(seed.ItemId, 1, null, null));
        await BackdateSubmissionAsync(old, DateTimeOffset.UtcNow.AddHours(-25));
        var recent = await SubmittedOrderAsync(seed.OrgId, new AddOrderLineRequest(seed.ItemId, 2, null, null));
        await BackdateSubmissionAsync(recent, DateTimeOffset.UtcNow.AddHours(-23));

        Assert.Equal(HttpStatusCode.OK, (await PartnerApproveAsync(old)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PartnerApproveAsync(recent)).StatusCode);

        Assert.Equal(ProvisioningStatus.Succeeded, (await WaitForOperationsAsync(recent, 1)).Single().Status);
        Assert.Equal(OrderStatus.Approved, (await ReloadAsync(old)).Status);
        Assert.Empty(await OperationsAsync(old));
        Assert.Equal(1, CartCreations);
        var readiness = await ReadinessAsync(old);
        Assert.False(readiness.Automatic);
        Assert.Equal(ProvisioningErrorCodes.AutoOrderTooOld, readiness.BlockedCode);
        Assert.True((await ReadinessAsync(recent)).Automatic);
    }

    // ---- (b) a failed order is never retried by itself; only the explicit PlatformAdmin retry ----

    [Fact]
    public async Task Guard_FailedOrder_IsNeverRetriedAutomatically_OnlyByThePlatformAdmin()
    {
        Create("Live", autoProvision: true);
        var seed = await SeedAsync();
        _factory.PartnerCenter.CheckoutOrderError = "Temporary checkout failure";
        var order = await ApprovedOrderAsync(seed.OrgId, new AddOrderLineRequest(seed.ItemId, 1, null, null));
        Assert.Equal(ProvisioningStatus.Failed, (await WaitForOperationsAsync(order, 1)).Single().Status);
        Assert.Equal(OrderStatus.ProvisioningFailed, (await ReloadAsync(order)).Status);
        _factory.PartnerCenter.CheckoutOrderError = null;

        // Restart recovery, a duplicate queue message and a second approval do not touch it.
        await RecoverAsync();
        await _factory.Services.GetRequiredService<ProvisioningQueue>().EnqueueAsync(order.Id, ProvisioningMode.Live, CancellationToken.None);
        var reloaded = await ReloadAsync(order);
        Assert.Equal(HttpStatusCode.Conflict, (await PartnerApproveAsync(reloaded)).StatusCode);
        await Task.Delay(300);
        Assert.Equal(1, Checkouts);
        Assert.Single(await OperationsAsync(order));
        Assert.Equal(OrderStatus.ProvisioningFailed, (await ReloadAsync(order)).Status);

        // A partner operator cannot retry it; the platform admin's explicit retry can.
        Assert.Equal(HttpStatusCode.Forbidden, (await ProvisionAsync(order, dryRun: false, as_: _operator)).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await ProvisionAsync(order, dryRun: false)).StatusCode);
        await WaitForOperationsAsync(order, 2);
        Assert.Equal(OrderStatus.Provisioned, (await ReloadAsync(order)).Status);
        Assert.Equal(1, CartCreations);
    }

    // ---- (c) idempotency: never buy twice ----

    [Fact]
    public async Task Guard_ConcurrentDoubleApproval_BuysOnce()
    {
        Create("Live", autoProvision: true);
        var seed = await SeedAsync();
        var order = await SubmittedOrderAsync(seed.OrgId, new AddOrderLineRequest(seed.ItemId, 1, null, null));

        var responses = await Task.WhenAll(PartnerApproveAsync(order), PartnerApproveAsync(order), PartnerApproveAsync(order));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        Assert.All(responses.Where(r => r.StatusCode != HttpStatusCode.OK), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
        await WaitForOperationsAsync(order, 1);
        Assert.Equal(OrderStatus.Provisioned, (await ReloadAsync(order)).Status);
        await Task.Delay(200);
        Assert.Single(await OperationsAsync(order));
        Assert.Equal(1, CartCreations);
        Assert.Equal(1, Checkouts);
    }

    [Fact]
    public async Task Guard_ConcurrentManualDoubleClick_BuysOnce()
    {
        Create("Live");
        var seed = await SeedAsync();
        var order = await ApprovedOrderAsync(seed.OrgId, new AddOrderLineRequest(seed.ItemId, 1, null, null));

        var responses = await Task.WhenAll(ProvisionAsync(order, dryRun: false), ProvisionAsync(order, dryRun: false), ProvisionAsync(order, dryRun: false));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Accepted);
        Assert.All(responses.Where(r => r.StatusCode != HttpStatusCode.Accepted), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
        await WaitForOperationsAsync(order, 1);
        Assert.Equal(OrderStatus.Provisioned, (await ReloadAsync(order)).Status);
        Assert.Single(await OperationsAsync(order));
        Assert.Equal(1, CartCreations);
        Assert.Equal(1, Checkouts);
    }

    [Fact]
    public async Task Guard_DuplicateQueueMessages_AndRestart_AfterSuccess_DoNotBuyAgain()
    {
        Create("Live", autoProvision: true);
        var seed = await SeedAsync();
        var order = await ApprovedOrderAsync(seed.OrgId, new AddOrderLineRequest(seed.ItemId, 1, null, null));
        await WaitForOperationsAsync(order, 1);
        Assert.Equal(OrderStatus.Provisioned, (await ReloadAsync(order)).Status);

        var queue = _factory.Services.GetRequiredService<ProvisioningQueue>();
        await queue.EnqueueAsync(order.Id, ProvisioningMode.Live, CancellationToken.None);
        await queue.EnqueueAsync(order.Id, ProvisioningMode.Live, CancellationToken.None);
        await RecoverAsync();
        await Task.Delay(300);

        Assert.Equal(1, CartCreations);
        Assert.Equal(1, Checkouts);
        Assert.Equal(OrderStatus.Provisioned, (await ReloadAsync(order)).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await ProvisionAsync(order, dryRun: false)).StatusCode);
    }

    /// <summary>
    /// The ORD-20261109-7C8B5E66 pattern: the purchase went through in Partner Center but this side lost the result (the
    /// process stopped before saving the cart ID, so recovery marked it failed). A retry must find the order, not buy again.
    /// </summary>
    [Fact]
    public async Task Guard_RetryAfterLostResult_FindsTheOrderInPartnerCenter_AndDoesNotBuyAgain()
    {
        Create("Live", autoProvision: true);
        var seed = await SeedAsync();
        var order = await ApprovedOrderAsync(seed.OrgId, new AddOrderLineRequest(seed.ItemId, 1, null, null));
        var first = (await WaitForOperationsAsync(order, 1)).Single();
        Assert.Equal(ProvisioningStatus.Succeeded, first.Status);
        await _factory.WithDbAsync(async db =>
        {
            var op = await db.ProvisioningOperations.SingleAsync(p => p.Id == first.Id);
            op.Status = ProvisioningStatus.Failed;
            op.Error = StartupRecovery.Reason;
            op.CartId = null;
            op.PartnerCenterOrderId = null;
            op.PartnerCenterSubscriptionId = null;
            (await db.Orders.SingleAsync(o => o.Id == order.Id)).Status = OrderStatus.ProvisioningFailed;
            return await db.SaveChangesAsync();
        });

        Assert.Equal(HttpStatusCode.Accepted, (await ProvisionAsync(order, dryRun: false)).StatusCode);
        var retry = (await WaitForOperationsAsync(order, 2)).OrderBy(o => o.CreatedAt).Last();

        Assert.Equal(ProvisioningStatus.NeedsReconciliation, retry.Status);
        Assert.StartsWith("pc-order-", retry.PartnerCenterOrderId);
        Assert.Equal(1, CartCreations);
        Assert.Equal(1, Checkouts);
        Assert.Equal(OrderStatus.ProvisioningFailed, (await ReloadAsync(order)).Status);
        Assert.Equal(ProvisioningErrorCodes.NothingToProvision, await ProblemCodeAsync(await ProvisionAsync(order, dryRun: false)));

        // The platform admin reconciles: Partner Center has it, so the line is done without a second purchase.
        var reconciled = await ReconcileAsync(order, retry.Id);
        Assert.Equal(HttpStatusCode.OK, reconciled.StatusCode);
        Assert.Equal(ProvisioningStatus.Succeeded, (await reconciled.Content.ReadFromJsonAsync<ProvisioningOperationDto>(Json))!.Status);
        Assert.Equal(OrderStatus.Provisioned, (await ReloadAsync(order)).Status);
        Assert.Equal(1, CartCreations);
    }

    [Fact]
    public async Task Guard_PurchaseReconciliation_WithoutAnOrderInPartnerCenter_AllowsAnExplicitRetry()
    {
        Create("Live");
        var seed = await SeedAsync();
        var order = await ApprovedOrderAsync(seed.OrgId, new AddOrderLineRequest(seed.ItemId, 1, null, null));
        // A previous attempt that left no trace in Partner Center, and a stale match for a different quantity.
        _factory.PartnerCenter.Orders.Enqueue(new PcOrder("pc-order-other", DateTimeOffset.UtcNow, "completed",
            [new PcOrderLineItem(0, "CFQ7TTC0LH18:0001:CFQ7TTC0J1FV", "pc-sub-other", 7)]));
        var opId = await _factory.WithDbAsync(async db =>
        {
            var o = await db.Orders.Include(x => x.Lines).SingleAsync(x => x.Id == order.Id);
            var op = new ProvisioningOperation
            {
                OrderId = o.Id,
                OrderLineId = o.Lines.Single().Id,
                OrganizationId = o.OrganizationId,
                Kind = OrderLineKind.NewSubscription,
                Mode = ProvisioningMode.Live,
                Status = ProvisioningStatus.NeedsReconciliation,
                RequestedBy = _platformAdmin.ObjectId,
                StartedAt = DateTimeOffset.UtcNow.AddMinutes(-5),
                Attempts = 1,
                IdempotencyKey = ProvisioningGate.LineIdempotencyKey(o.Lines.Single().Id),
            };
            db.ProvisioningOperations.Add(op);
            o.Status = OrderStatus.ProvisioningFailed;
            await db.SaveChangesAsync();
            return op.Id;
        });

        var reconciled = await ReconcileAsync(order, opId);
        Assert.Equal(ProvisioningStatus.Failed, (await reconciled.Content.ReadFromJsonAsync<ProvisioningOperationDto>(Json))!.Status);
        Assert.Empty(_factory.PartnerCenter.Writes);

        Assert.Equal(HttpStatusCode.Accepted, (await ProvisionAsync(order, dryRun: false)).StatusCode);
        await WaitForOperationsAsync(order, 2);
        Assert.Equal(OrderStatus.Provisioned, (await ReloadAsync(order)).Status);
        Assert.Equal(1, CartCreations);
    }

    [Fact]
    public async Task Guard_EveryAttemptOfALine_CreatesItsCartWithTheSameIdempotencyKey()
    {
        Create("Live", autoProvision: true);
        var seed = await SeedAsync();
        var order = await SubmittedOrderAsync(seed.OrgId, new AddOrderLineRequest(seed.ItemId, 1, null, null));
        var lineId = order.Lines.Single().Id;
        var key = ProvisioningGate.LineIdempotencyKey(lineId).ToString();
        // Partner Center created this cart for that key, but its response never arrived (no cart ID was saved).
        _factory.PartnerCenter.CartsByRequestId[key] = "c0ffee00-0000-4000-8000-000000000001";
        _factory.PartnerCenter.Carts["c0ffee00-0000-4000-8000-000000000001"] = new System.Text.Json.Nodes.JsonObject
        {
            ["id"] = "c0ffee00-0000-4000-8000-000000000001",
            ["status"] = "Active",
            ["expirationTimestamp"] = DateTimeOffset.UtcNow.AddDays(6).ToString("O"),
            ["lineItems"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["catalogItemId"] = "CFQ7TTC0LH18:0001:CFQ7TTC0J1FV", ["quantity"] = 1 }),
        };

        Assert.Equal(HttpStatusCode.OK, (await PartnerApproveAsync(order)).StatusCode);
        var op = (await WaitForOperationsAsync(order, 1)).Single();

        Assert.Equal(ProvisioningStatus.Succeeded, op.Status);
        Assert.Equal(key, _factory.PartnerCenter.Writes.Single(w => w.PathAndQuery.EndsWith("/carts")).RequestId);
        Assert.Equal(1, _factory.PartnerCenter.CheckoutCounts["c0ffee00-0000-4000-8000-000000000001"]);
        Assert.Single(_factory.PartnerCenter.Carts);
    }

    [Fact]
    public async Task Guard_RetryOfAnExpiredUnsubmittedCart_CreatesANewCartOnce()
    {
        Create("Live");
        var seed = await SeedAsync();
        _factory.PartnerCenter.CheckoutOrderError = "Temporary checkout failure";
        var order = await ApprovedOrderAsync(seed.OrgId, new AddOrderLineRequest(seed.ItemId, 1, null, null));
        await ProvisionAsync(order, dryRun: false);
        var failed = (await WaitForOperationsAsync(order, 1)).Single();
        var cartId = (await OperationsAsync(order)).Single().CartId!;
        _factory.PartnerCenter.Carts[cartId]["expirationTimestamp"] = DateTimeOffset.UtcNow.AddMinutes(-1).ToString("O");
        _factory.PartnerCenter.CheckoutOrderError = null;

        Assert.Equal(HttpStatusCode.Accepted, (await ProvisionAsync(order, dryRun: false)).StatusCode);
        await WaitForOperationsAsync(order, 2);

        Assert.Equal(OrderStatus.Provisioned, (await ReloadAsync(order)).Status);
        Assert.Equal(2, CartCreations);
        // The expired cart is never checked out again; the new one is checked out once.
        Assert.Equal(1, _factory.PartnerCenter.CheckoutCounts[cartId]);
        Assert.Equal(1, _factory.PartnerCenter.CheckoutCounts.Single(c => c.Key != cartId).Value);
        Assert.Equal(ProvisioningStatus.Failed, failed.Status);
    }

    [Fact]
    public async Task Guard_WhenPartnerCenterOrdersCannotBeRead_TheRetrySendsNothing()
    {
        Create("Live");
        var seed = await SeedAsync();
        var order = await ApprovedOrderAsync(seed.OrgId, new AddOrderLineRequest(seed.ItemId, 1, null, null));
        await _factory.WithDbAsync(async db =>
        {
            var o = await db.Orders.Include(x => x.Lines).SingleAsync(x => x.Id == order.Id);
            db.ProvisioningOperations.Add(new ProvisioningOperation
            {
                OrderId = o.Id,
                OrderLineId = o.Lines.Single().Id,
                OrganizationId = o.OrganizationId,
                Kind = OrderLineKind.NewSubscription,
                Mode = ProvisioningMode.Live,
                Status = ProvisioningStatus.Failed,
                RequestedBy = _platformAdmin.ObjectId,
                StartedAt = DateTimeOffset.UtcNow.AddMinutes(-5),
                Attempts = 1,
                Error = StartupRecovery.Reason,
            });
            o.Status = OrderStatus.ProvisioningFailed;
            return await db.SaveChangesAsync();
        });
        _factory.PartnerCenter.OrdersFailure = HttpStatusCode.Forbidden;

        Assert.Equal(HttpStatusCode.Accepted, (await ProvisionAsync(order, dryRun: false)).StatusCode);
        var retry = (await WaitForOperationsAsync(order, 2)).OrderBy(o => o.CreatedAt).Last();

        Assert.Equal(ProvisioningStatus.Failed, retry.Status);
        Assert.Contains("Could not verify", retry.Error);
        Assert.Empty(_factory.PartnerCenter.Writes);
    }

    [Fact]
    public async Task Guard_Database_AllowsOnlyOneActiveLivePurchasePerLine()
    {
        Create("Live");
        var seed = await SeedAsync();
        var order = await ApprovedOrderAsync(seed.OrgId, new AddOrderLineRequest(seed.ItemId, 1, null, null));
        ProvisioningOperation Op(Guid lineId, ProvisioningStatus status, ProvisioningMode mode = ProvisioningMode.Live) => new()
        {
            OrderId = order.Id,
            OrderLineId = lineId,
            OrganizationId = order.OrganizationId,
            Kind = OrderLineKind.NewSubscription,
            Mode = mode,
            Status = status,
            RequestedBy = _platformAdmin.ObjectId,
        };
        var lineId = order.Lines.Single().Id;

        // Failed attempts and dry runs can pile up; a second active live purchase cannot.
        await _factory.WithDbAsync(async db =>
        {
            db.ProvisioningOperations.AddRange(Op(lineId, ProvisioningStatus.Failed), Op(lineId, ProvisioningStatus.Failed),
                Op(lineId, ProvisioningStatus.DryRunCompleted, ProvisioningMode.DryRun), Op(lineId, ProvisioningStatus.Succeeded));
            return await db.SaveChangesAsync();
        });
        await Assert.ThrowsAnyAsync<DbUpdateException>(() => _factory.WithDbAsync(async db =>
        {
            db.ProvisioningOperations.Add(Op(lineId, ProvisioningStatus.Pending));
            return await db.SaveChangesAsync();
        }));
    }
}
