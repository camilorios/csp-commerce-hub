using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Marketplace;
using CspCommerce.Api.Organizations;
using CspCommerce.Api.PartnerCenter;
using CspCommerce.Api.Provisioning;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CspCommerce.Api.Tests;

/// <summary>
/// SYNC-ONLINE-01: "Mis suscripciones" close to Partner Center without a manual sync (read after each write, reconciler of
/// pending writes, periodic sync with its lock, the customer's "Actualizar"), self-service direct execution and the
/// append-only change log. Partner Center is the simulator; nothing here writes anything new to it.
/// </summary>
public sealed class SyncOnlineTests : IDisposable
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;

    private readonly Guid _tenant = Guid.NewGuid();
    private readonly TestUser _customerAdmin = TestUser.Customer();
    private readonly TestUser _customerUser = TestUser.Customer();
    private readonly TestUser _operator = TestUser.Operator();
    private readonly TestUser _platformAdmin = TestUser.Admin();
    private readonly SettableTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private ApiFactory _factory = null!;

    public void Dispose() => _factory?.Dispose();

    private void Create(bool direct = false, bool allowlisted = true, string mode = "Live", Dictionary<string, string>? extra = null)
    {
        var settings = new Dictionary<string, string>
        {
            ["PartnerCenter:Writes:Mode"] = mode,
            ["PartnerCenter:Writes:AutoProvision"] = "true",
            ["PartnerCenter:Writes:AutoProvisionEnabledAt"] = DateTimeOffset.UtcNow.AddDays(-1).ToString("O"),
            ["PartnerCenter:Writes:TenantAllowlist:0"] = allowlisted ? _tenant.ToString() : Guid.NewGuid().ToString(),
            ["PartnerCenter:Writes:PartnerOnRecordAttestationAccepted"] = "true",
            ["PartnerCenter:Writes:SelfServiceDirectExecution"] = direct.ToString(),
        };
        foreach (var (k, v) in extra ?? [])
        {
            settings[k] = v;
        }
        _factory = new ApiFactory { Settings = settings, Clock = _clock };
    }

    private sealed record Seeded(Guid OrgId, Guid SubscriptionId, Guid ItemId);

    private async Task<Seeded> SeedAsync(int quantity = 10, string pcId = "pc-sub-1", Guid? tenant = null, TestUser? admin = null)
    {
        var org = await _factory.SeedOrganizationAsync("Online " + Guid.NewGuid(),
            ((admin ?? _customerAdmin).ObjectId, OrganizationRole.CustomerAdmin), (_customerUser.ObjectId, OrganizationRole.CustomerUser));
        var until = DateTimeOffset.UtcNow.AddDays(5);
        var ids = await _factory.WithDbAsync(async db =>
        {
            (await db.Organizations.SingleAsync(x => x.Id == org.Id)).PartnerCenterTenantId = tenant ?? _tenant;
            var item = await db.CatalogItems.FirstOrDefaultAsync(i => i.PartnerCenterProductId == "CFQ7TTC0LH18");
            if (item is null)
            {
                item = new CatalogItem
                {
                    Sku = "M365-BS-" + Guid.NewGuid().ToString("N")[..6],
                    Name = "Microsoft 365 Business Standard",
                    Category = new ProductCategory { Name = "M365", Slug = "m365-" + Guid.NewGuid().ToString("N")[..6] },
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
                };
                db.CatalogItems.Add(item);
            }
            var sub = new CustomerSubscription
            {
                OrganizationId = org.Id,
                PartnerCenterSubscriptionId = pcId,
                OfferId = "CFQ7TTC0LH18:0001:CFQ7TTC0J1FV",
                OfferName = "Microsoft 365 Business Standard",
                FriendlyName = "Microsoft 365 Business Standard",
                ProductType = "OnlineServicesNCE",
                TermDuration = "P1Y",
                BillingCycle = "monthly",
                Quantity = quantity,
                Status = "active",
                CancellationAllowedUntilDate = until,
                LastSyncedAt = DateTimeOffset.UtcNow.AddDays(-1),
            };
            db.CustomerSubscriptions.Add(sub);
            await db.SaveChangesAsync();
            return (sub.Id, item.Id);
        });
        _factory.PartnerCenter.SubscriptionResources[pcId] = FakePartnerCenter.SubscriptionResource(pcId, quantity, until, (quantity, until));
        return new Seeded(org.Id, ids.Item1, ids.Item2);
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

    private async Task ApproveAsync(OrderDto order)
    {
        var approved = await As(_operator).PostAsJsonAsync($"/api/v1/organizations/{order.OrganizationId}/orders/{order.Id}/partner-approval",
            new OrderActionRequest(order.ConcurrencyStamp, null), Json);
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
    }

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

    private async Task WaitForOrderSettledAsync(Guid orderId)
    {
        for (var i = 0; i < 200 && await _factory.WithDbAsync(db => db.Orders.AsNoTracking().AnyAsync(o => o.Id == orderId && o.Status == OrderStatus.Provisioning)); i++)
        {
            await Task.Delay(50);
        }
    }

    private Task<CustomerSubscription> SubscriptionAsync(Guid id) =>
        _factory.WithDbAsync(db => db.CustomerSubscriptions.AsNoTracking().SingleAsync(s => s.Id == id));

    private Task<List<SubscriptionChangeLogEntry>> LogAsync(Guid orgId) =>
        _factory.WithDbAsync(async db => (await db.SubscriptionChangeLog.AsNoTracking().Where(e => e.OrganizationId == orgId).ToListAsync())
            .OrderBy(e => e.OccurredAtMs).ToList());

    private int SubscriptionReads(string pcId) =>
        _factory.PartnerCenter.Requests.Count(r => r.Method == HttpMethod.Get && r.PathAndQuery.EndsWith($"/subscriptions/{pcId}", StringComparison.Ordinal));

    // ---------------------------------------------------------------- read after write

    [Fact]
    public async Task QuantityChange_ReadsTheSubscriptionBackRightAfterThePatch_AndLogsRequestAndResult()
    {
        Create();
        var seed = await SeedAsync(10);
        var order = await RequestChangeAsync(seed, 12);
        await ApproveAsync(order);
        var op = await WaitForOperationAsync(order.Id);

        Assert.Equal(ProvisioningStatus.Succeeded, op.Status);
        Assert.NotNull(op.SourceConfirmedAt);
        Assert.Null(op.SourceCheckDueAtMs);
        // The PATCH is followed by a GET of the same subscription (read-only), saved with the operation.
        var requests = _factory.PartnerCenter.Requests.ToList();
        var patch = requests.FindIndex(r => r.Method == HttpMethod.Patch);
        Assert.Contains(requests.Skip(patch + 1), r => r.Method == HttpMethod.Get && r.PathAndQuery.EndsWith("/subscriptions/pc-sub-1", StringComparison.Ordinal));
        var sub = await SubscriptionAsync(seed.SubscriptionId);
        Assert.Equal(12, sub.Quantity);
        Assert.True(sub.LastSyncedAt > DateTimeOffset.UtcNow.AddMinutes(-5));

        var log = await LogAsync(seed.OrgId);
        var requested = Assert.Single(log, e => e.Result == ChangeResult.Requested && e.Source == ChangeSource.SelfServicePortal);
        Assert.Equal(ChangeAction.Increase, requested.Action);
        Assert.Equal((10, 12), (requested.QuantityBefore, requested.QuantityAfter));
        Assert.Equal(_customerAdmin.ObjectId, requested.ActorObjectId);
        Assert.Equal(("Test User", "test.user@example.test", ChangeActorRole.Customer), (requested.ActorName, requested.ActorUpn, requested.ActorRole));
        Assert.Equal(order.Number, requested.OrderNumber);
        var result = Assert.Single(log, e => e.Source == ChangeSource.AutoProvisioning);
        Assert.Equal((ChangeResult.Sent, 10, 12), (result.Result, result.QuantityBefore, result.QuantityAfter));
        Assert.Equal(op.RequestId.ToString(), result.PartnerCenterRequestId);
        // CHANGELOG-APPLIED-01: the read right after the write showed it, so "Aplicado" follows in the same save.
        var applied = Assert.Single(log, e => e.Result == ChangeResult.Applied);
        Assert.Equal((ChangeSource.ProvisioningReadBack, 10, 12, op.RequestId.ToString()),
            (applied.Source, applied.QuantityBefore, applied.QuantityAfter, applied.PartnerCenterRequestId));
        Assert.True(applied.OccurredAtMs > result.OccurredAtMs);
    }

    [Fact]
    public async Task Cancellation_ReadsBackTheDeletedStatus()
    {
        Create();
        var seed = await SeedAsync(4);
        var response = await As(_customerAdmin).PostAsync($"/api/v1/organizations/{seed.OrgId}/subscriptions/{seed.SubscriptionId}/cancellation", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var order = (await response.Content.ReadFromJsonAsync<OrderDto>(Json))!;
        Assert.Equal(OrderStatus.PendingPartnerReview, order.Status);
        await ApproveAsync(order);
        var op = await WaitForOperationAsync(order.Id);

        Assert.Equal(ProvisioningStatus.Succeeded, op.Status);
        Assert.Equal("deleted", (await SubscriptionAsync(seed.SubscriptionId)).Status);
        Assert.Contains(await LogAsync(seed.OrgId), e => e.Action == ChangeAction.Cancellation && e.Result == ChangeResult.Applied && e.StatusAfter == "deleted");
    }

    [Fact]
    public async Task ReadFailure_AfterTheWrite_KeepsTheWrite_AndSchedulesTheReconciler()
    {
        Create();
        var seed = await SeedAsync(10);
        var order = await RequestChangeAsync(seed, 11);
        // Every read of the subscription after the PATCH fails (the PATCH itself answers 200).
        _factory.PartnerCenter.FailSubscriptionReadsAfterPatch = true;
        await ApproveAsync(order);
        var op = await WaitForOperationAsync(order.Id);
        var reads = SubscriptionReads("pc-sub-1");

        Assert.Equal(ProvisioningStatus.Succeeded, op.Status);
        Assert.True(reads >= 2); // the read that decides the change, and the one right after it
        Assert.NotNull(op.SourceCheckDueAtMs);
        Assert.Null(op.SourceConfirmedAt);
        Assert.Equal(11, (await SubscriptionAsync(seed.SubscriptionId)).Quantity);
        Assert.Contains(await LogAsync(seed.OrgId), e => e.Result == ChangeResult.Sent && e.ResultCode == "partner-center-not-reflected" && e.QuantityAfter == 11);
        Assert.DoesNotContain(await LogAsync(seed.OrgId), e => e.Result == ChangeResult.Applied);
    }

    [Fact]
    public async Task Purchase_IsConfirmedByTheReconciler_OnceMicrosoftReturnsIt()
    {
        Create();
        var seed = await SeedAsync(10);
        var customer = As(_customerAdmin);
        var draft = (await (await customer.PostAsync($"/api/v1/organizations/{seed.OrgId}/orders", null)).Content.ReadFromJsonAsync<OrderDto>(Json))!;
        draft = (await (await customer.PostAsJsonAsync($"/api/v1/organizations/{seed.OrgId}/orders/{draft.Id}/lines",
            new AddOrderLineRequest(seed.ItemId, 2, null, null), Json)).Content.ReadFromJsonAsync<OrderDto>(Json))!;
        var order = (await (await customer.PostAsJsonAsync($"/api/v1/organizations/{seed.OrgId}/orders/{draft.Id}/submit",
            new OrderActionRequest(draft.ConcurrencyStamp, null, true), Json)).Content.ReadFromJsonAsync<OrderDto>(Json))!;
        await ApproveAsync(order);
        var op = await WaitForOperationAsync(order.Id);

        // Microsoft does not return the new subscription yet: the purchase shows as "syncing" and a check is scheduled.
        Assert.Equal(ProvisioningStatus.Succeeded, op.Status);
        Assert.NotNull(op.SourceCheckDueAtMs);
        Assert.Contains(await LogAsync(seed.OrgId), e => e.Action == ChangeAction.Purchase && e.Source == ChangeSource.SelfServicePortal);

        var reconciler = _factory.Services.GetRequiredService<PendingChangesReconciler>();
        _factory.PartnerCenter.SubscriptionResources[op.PartnerCenterSubscriptionId!] =
            FakePartnerCenter.SubscriptionResource(op.PartnerCenterSubscriptionId!, 2, DateTimeOffset.UtcNow.AddDays(7));
        Assert.Equal(0, await reconciler.RunOnceAsync(default)); // not due yet
        _clock.Now = _clock.Now.AddSeconds(31);
        Assert.Equal(1, await reconciler.RunOnceAsync(default));

        var confirmed = await _factory.WithDbAsync(db => db.ProvisioningOperations.AsNoTracking().SingleAsync(p => p.Id == op.Id));
        Assert.NotNull(confirmed.SourceConfirmedAt);
        Assert.Null(confirmed.SourceCheckDueAtMs);
        var sub = await _factory.WithDbAsync(db => db.CustomerSubscriptions.AsNoTracking().SingleAsync(s => s.SourceOrderLineId == op.OrderLineId));
        Assert.Null(sub.PendingSourceSince);
        var purchaseLog = await LogAsync(seed.OrgId);
        Assert.Contains(purchaseLog, e => e.Action == ChangeAction.Purchase && e.Result == ChangeResult.Sent && e.QuantityAfter == 2);
        var appliedPurchase = Assert.Single(purchaseLog, e => e.Action == ChangeAction.Purchase && e.Result == ChangeResult.Applied);
        Assert.Equal((ChangeSource.PendingReconciler, 0, 2), (appliedPurchase.Source, appliedPurchase.QuantityBefore, appliedPurchase.QuantityAfter));
    }

    // ---------------------------------------------------------------- reconciler (202)

    [Fact]
    public async Task Patch202_IsPolledWithBackoff_UntilPartnerCenterShowsIt()
    {
        Create();
        var seed = await SeedAsync(10);
        _factory.PartnerCenter.PatchReturnsAccepted = true;
        _factory.PartnerCenter.AcceptedPatchVisibleAfterReads = 2;
        var order = await RequestChangeAsync(seed, 12);
        await ApproveAsync(order);
        var op = await WaitForOperationAsync(order.Id);

        Assert.Equal(ProvisioningStatus.Accepted, op.Status);
        Assert.NotNull(op.SourceCheckDueAtMs);
        Assert.Equal(10, (await SubscriptionAsync(seed.SubscriptionId)).Quantity);
        var listed = (await As(_customerAdmin).GetFromJsonAsync<List<SubscriptionDto>>($"/api/v1/organizations/{seed.OrgId}/subscriptions", Json))!.Single();
        Assert.Equal(SubscriptionChangeState.Applying, listed.QuantityChange!.State);
        var status = (await As(_customerAdmin).GetFromJsonAsync<SubscriptionSyncStatusDto>($"/api/v1/organizations/{seed.OrgId}/subscriptions/sync-status", Json))!;
        Assert.True(status.HasPendingChanges);

        var reconciler = _factory.Services.GetRequiredService<PendingChangesReconciler>();
        var readsBefore = SubscriptionReads("pc-sub-1");
        Assert.Equal(0, await reconciler.RunOnceAsync(default));
        Assert.Equal(readsBefore, SubscriptionReads("pc-sub-1")); // not due: nothing read

        _clock.Now = _clock.Now.AddSeconds(31);
        Assert.Equal(0, await reconciler.RunOnceAsync(default)); // read, still the old quantity
        var after1 = await _factory.WithDbAsync(db => db.ProvisioningOperations.AsNoTracking().SingleAsync(p => p.Id == op.Id));
        Assert.Equal(1, after1.SourceChecks);
        Assert.Equal(_clock.Now.AddMinutes(1).ToUnixTimeMilliseconds(), after1.SourceCheckDueAtMs);

        _clock.Now = _clock.Now.AddSeconds(61);
        Assert.Equal(1, await reconciler.RunOnceAsync(default));
        var settled = await _factory.WithDbAsync(db => db.ProvisioningOperations.AsNoTracking().SingleAsync(p => p.Id == op.Id));
        Assert.Equal(ProvisioningStatus.Succeeded, settled.Status);
        Assert.Null(settled.SourceCheckDueAtMs);
        Assert.Equal(12, (await SubscriptionAsync(seed.SubscriptionId)).Quantity);
        var log = await LogAsync(seed.OrgId);
        Assert.Contains(log, e => e.Result == ChangeResult.Sent && e.ResultCode == "partner-center-accepted" && e.QuantityAfter == 12);
        Assert.Contains(log, e => e.Result == ChangeResult.Applied && e.QuantityBefore == 10 && e.QuantityAfter == 12);
        Assert.DoesNotContain(log, e => e.Source == ChangeSource.PartnerCenterSync);
        Assert.Single(_factory.PartnerCenter.Writes); // only the original PATCH: the reconciler only reads
    }

    [Fact]
    public async Task Reconciler_GivesUp_AfterPendingMaxAge_LeavingItToThePeriodicSync()
    {
        Create(extra: new() { ["PartnerCenter:OnlineSync:PendingMaxAge"] = "00:02:00" });
        var seed = await SeedAsync(10);
        _factory.PartnerCenter.PatchReturnsAccepted = true;
        _factory.PartnerCenter.AcceptedPatchVisibleAfterReads = 100;
        var order = await RequestChangeAsync(seed, 12);
        await ApproveAsync(order);
        var op = await WaitForOperationAsync(order.Id);
        var reconciler = _factory.Services.GetRequiredService<PendingChangesReconciler>();

        _clock.Now = _clock.Now.AddMinutes(3);
        Assert.Equal(0, await reconciler.RunOnceAsync(default));
        var after = await _factory.WithDbAsync(db => db.ProvisioningOperations.AsNoTracking().SingleAsync(p => p.Id == op.Id));
        Assert.Null(after.SourceCheckDueAtMs);
        Assert.Equal(ProvisioningStatus.Accepted, after.Status);
    }

    // ---------------------------------------------------------------- periodic sync

    [Fact]
    public async Task ScheduledSync_RunsOncePerSlot_NeverAlongsideAnotherRun_AndOnlyForActiveCustomers()
    {
        Create(extra: new() { ["PartnerCenter:OnlineSync:SubscriptionIntervalMinutes"] = "15" });
        var seed = await SeedAsync(10);
        var idle = await _factory.SeedOrganizationAsync("No members " + Guid.NewGuid());
        var idleTenant = Guid.NewGuid();
        await _factory.WithDbAsync(async db =>
        {
            (await db.Organizations.SingleAsync(o => o.Id == idle.Id)).PartnerCenterTenantId = idleTenant;
            return await db.SaveChangesAsync();
        });
        _factory.PartnerCenter.Subscriptions[_tenant] = [FakePartnerCenter.Subscription("pc-sub-1", "Microsoft 365 Business Standard", 14)];
        var scheduler = _factory.Services.GetRequiredService<OnlineSyncScheduler>();
        var runner = _factory.Services.GetRequiredService<SyncRunner>();

        var runId = await scheduler.TryStartAsync(SyncKind.Subscriptions, default);
        Assert.NotNull(runId);
        // Same slot, or a manual run of the same kind while it is active: refused (one active run per kind, across replicas).
        Assert.Null(await scheduler.TryStartAsync(SyncKind.Subscriptions, default));
        var manual = await As(_operator).PostAsync("/api/v1/partner-center/sync/subscriptions", null);
        Assert.Equal(HttpStatusCode.Conflict, manual.StatusCode);

        await runner.ExecuteAsync(runId!.Value, default);
        var run = await _factory.WithDbAsync(db => db.SyncRuns.AsNoTracking().SingleAsync(r => r.Id == runId));
        Assert.Equal((SyncTrigger.Scheduled, SyncStatus.Succeeded), (run.Trigger, run.Status));
        Assert.Equal(14, (await SubscriptionAsync(seed.SubscriptionId)).Quantity);
        Assert.DoesNotContain(_factory.PartnerCenter.Requests, r => r.PathAndQuery.Contains(idleTenant.ToString()));
        // The change made in Partner Center is in the log, as detected by the sync.
        var detected = Assert.Single(await LogAsync(seed.OrgId));
        Assert.Equal((ChangeSource.PartnerCenterSync, ChangeAction.Increase, 10, 14), (detected.Source, detected.Action, detected.QuantityBefore, detected.QuantityAfter));
        Assert.Equal((ChangeResult.Detected, ChangeLog.DetectedCode), (detected.Result, detected.ResultCode));

        // The console shows it as automatic, and the next slot.
        var runs = (await As(_operator).GetFromJsonAsync<List<SyncRunDto>>("/api/v1/partner-center/sync/runs", Json))!;
        Assert.Equal(SyncTrigger.Scheduled, runs.Single(r => r.Id == runId).Trigger);
        var schedule = (await As(_operator).GetFromJsonAsync<List<SyncScheduleDto>>("/api/v1/partner-center/sync/schedule", Json))!;
        var subs = schedule.Single(s => s.Kind == SyncKind.Subscriptions);
        Assert.True(subs.Enabled);
        Assert.True(subs.NextRunAt > _clock.Now);
        Assert.False(schedule.Single(s => s.Kind == SyncKind.Customers).Enabled);

        // Next slot: due again.
        _clock.Now = _clock.Now.AddMinutes(15);
        Assert.NotNull(await scheduler.TryStartAsync(SyncKind.Subscriptions, default));
    }

    [Fact]
    public async Task ScheduledSync_IsOff_WhenTheIntervalIsZero()
    {
        Create();
        await SeedAsync(10);
        Assert.Null(await _factory.Services.GetRequiredService<OnlineSyncScheduler>().TryStartAsync(SyncKind.Subscriptions, default));
    }

    // ---------------------------------------------------------------- customer "Actualizar"

    [Fact]
    public async Task CustomerRefresh_SyncsOnlyTheirOrganization_AndIsRateLimited()
    {
        Create();
        var seed = await SeedAsync(10);
        var otherTenant = Guid.NewGuid();
        var otherAdmin = TestUser.Customer();
        var other = await SeedAsync(3, "pc-sub-other", otherTenant, otherAdmin);
        _factory.PartnerCenter.Subscriptions[_tenant] = [FakePartnerCenter.Subscription("pc-sub-1", "Microsoft 365 Business Standard", 9)];
        _factory.PartnerCenter.Subscriptions[otherTenant] = [FakePartnerCenter.Subscription("pc-sub-other", "Microsoft 365 Business Standard", 30)];

        var first = await As(_customerUser).PostAsync($"/api/v1/organizations/{seed.OrgId}/subscriptions/refresh", null);
        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        var run = (await first.Content.ReadFromJsonAsync<SyncRunDto>(Json))!;
        Assert.Equal((SyncTrigger.Customer, seed.OrgId), (run.Trigger, run.OrganizationId));
        for (var i = 0; i < 200 && (await SubscriptionAsync(seed.SubscriptionId)).Quantity != 9; i++)
        {
            await Task.Delay(50);
        }
        Assert.Equal(9, (await SubscriptionAsync(seed.SubscriptionId)).Quantity);
        // The quantity is saved before the run is closed: until it is, a new "Actualizar" is answered with that run (202),
        // not with the cooldown (429). Wait for the run itself, not for its side effect (under CPU load the gap is long).
        for (var i = 0; i < 200 && await _factory.WithDbAsync(db => db.SyncRuns.AnyAsync(r => r.Id == run.Id &&
                 (r.Status == SyncStatus.Pending || r.Status == SyncStatus.Running))); i++)
        {
            await Task.Delay(50);
        }
        Assert.Equal(3, (await SubscriptionAsync(other.SubscriptionId)).Quantity); // another customer is never read
        Assert.DoesNotContain(_factory.PartnerCenter.Requests, r => r.PathAndQuery.Contains(otherTenant.ToString()));

        // Within the cooldown: 429 with Retry-After, for the same organization only.
        var again = await As(_customerAdmin).PostAsync($"/api/v1/organizations/{seed.OrgId}/subscriptions/refresh", null);
        Assert.Equal(HttpStatusCode.TooManyRequests, again.StatusCode);
        Assert.True(again.Headers.RetryAfter?.Delta > TimeSpan.Zero);
        Assert.Equal("subscription-refresh-too-soon", (await again.Content.ReadFromJsonAsync<JsonObject>(Json))!["code"]!.GetValue<string>());
        var status = (await As(_customerAdmin).GetFromJsonAsync<SubscriptionSyncStatusDto>($"/api/v1/organizations/{seed.OrgId}/subscriptions/sync-status", Json))!;
        Assert.NotNull(status.RefreshAvailableAt);
        Assert.Equal(5, status.ExpectedPropagationMinutes);
        Assert.Equal(HttpStatusCode.Accepted, (await As(otherAdmin).PostAsync($"/api/v1/organizations/{other.OrgId}/subscriptions/refresh", null)).StatusCode);

        // After the window, it can be used again.
        _clock.Now = _clock.Now.AddMinutes(2);
        for (var i = 0; i < 100 && await _factory.WithDbAsync(db => db.SyncRuns.AnyAsync(r => r.OrganizationId == seed.OrgId && r.Status != SyncStatus.Succeeded)); i++)
        {
            await Task.Delay(50);
        }
        Assert.Equal(HttpStatusCode.Accepted, (await As(_customerAdmin).PostAsync($"/api/v1/organizations/{seed.OrgId}/subscriptions/refresh", null)).StatusCode);
    }

    [Fact]
    public async Task CustomerRefresh_StatusAndHistory_AreIsolatedByTenant()
    {
        Create();
        var seed = await SeedAsync(10);
        var stranger = TestUser.Customer();
        await _factory.SeedOrganizationAsync("Stranger " + Guid.NewGuid(), (stranger.ObjectId, OrganizationRole.CustomerAdmin));
        await RequestChangeAsync(seed, 12);

        Assert.Equal(HttpStatusCode.NotFound, (await As(stranger).PostAsync($"/api/v1/organizations/{seed.OrgId}/subscriptions/refresh", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await As(stranger).GetAsync($"/api/v1/organizations/{seed.OrgId}/subscriptions/sync-status")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await As(stranger).GetAsync($"/api/v1/organizations/{seed.OrgId}/subscription-changes")).StatusCode);
        // The console's log is partner-only.
        Assert.Equal(HttpStatusCode.Forbidden, (await As(_customerAdmin).GetAsync("/api/v1/subscription-changes")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await As(TestUser.Finance()).GetAsync("/api/v1/subscription-changes")).StatusCode);

        var own = (await As(_customerUser).GetFromJsonAsync<PagedResult<CustomerChangeLogDto>>($"/api/v1/organizations/{seed.OrgId}/subscription-changes", Json))!;
        Assert.Equal(ChangeAction.Increase, Assert.Single(own.Items).Action);
    }

    // ---------------------------------------------------------------- change log (console)

    [Fact]
    public async Task ChangeLog_ConsoleListsFiltersAndExports_AndHasNoWriteEndpoints()
    {
        Create();
        var seed = await SeedAsync(10);
        var otherTenant = Guid.NewGuid();
        var other = await SeedAsync(3, "pc-sub-other", otherTenant, TestUser.Customer());
        await RequestChangeAsync(seed, 12);
        await _factory.WithDbAsync(async db =>
        {
            db.SubscriptionChangeLog.Add(new SubscriptionChangeLogEntry
            {
                OccurredAt = DateTimeOffset.UtcNow,
                OccurredAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                OrganizationId = other.OrgId,
                ActorRole = ChangeActorRole.System,
                Source = ChangeSource.PartnerCenterSync,
                Action = ChangeAction.Decrease,
                Result = ChangeResult.Succeeded,
                ProductName = "=HYPERLINK(\"http://evil\")",
            });
            return await db.SaveChangesAsync();
        });

        var all = (await As(_operator).GetFromJsonAsync<PagedResult<SubscriptionChangeLogDto>>("/api/v1/subscription-changes?pageSize=1", Json))!;
        Assert.True(all.TotalCount >= 2);
        Assert.Single(all.Items);
        var mine = (await As(_platformAdmin).GetFromJsonAsync<PagedResult<SubscriptionChangeLogDto>>(
            $"/api/v1/subscription-changes?organizationId={seed.OrgId}&action=Increase&source=SelfServicePortal&result=Requested&user=test.user", Json))!;
        var row = Assert.Single(mine.Items);
        Assert.Equal(seed.OrgId, row.OrganizationId);
        Assert.Equal(_tenant, row.CustomerTenantId);
        Assert.Empty((await As(_operator).GetFromJsonAsync<PagedResult<SubscriptionChangeLogDto>>(
            $"/api/v1/subscription-changes?organizationId={seed.OrgId}&source=PartnerCenterSync", Json))!.Items);

        var csv = await As(_operator).GetAsync("/api/v1/subscription-changes/export");
        Assert.Equal("text/csv", csv.Content.Headers.ContentType?.MediaType);
        var text = await csv.Content.ReadAsStringAsync();
        Assert.StartsWith("occurredAtUtc,organization", text.TrimStart('\uFEFF'));
        Assert.Contains("\"'=HYPERLINK", text); // formulas are neutralized
        Assert.Equal(HttpStatusCode.Forbidden, (await As(_customerAdmin).GetAsync("/api/v1/subscription-changes/export")).StatusCode);

        // Append-only: no endpoint updates or deletes change log rows.
        var routes = _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => (e.RoutePattern.RawText ?? "").Contains("subscription-changes", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(routes);
        Assert.All(routes, e => Assert.Equal(["GET"], e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods));
        var delete = await As(_platformAdmin).DeleteAsync($"/api/v1/subscription-changes/{row.Id}");
        Assert.Contains(delete.StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed });
        Assert.Single((await As(_operator).GetFromJsonAsync<PagedResult<SubscriptionChangeLogDto>>(
            $"/api/v1/subscription-changes?organizationId={seed.OrgId}", Json))!.Items);
    }

    [Fact]
    public async Task ChangeLog_RejectsUpdatesAndDeletes_InPostgreSql()
    {
        if (!ApiFactory.UsesPostgres)
        {
            return;
        }
        Create();
        var seed = await SeedAsync(10);
        await RequestChangeAsync(seed, 12);
        await Assert.ThrowsAnyAsync<Exception>(() => _factory.WithDbAsync(db =>
            db.SubscriptionChangeLog.Where(e => e.OrganizationId == seed.OrgId).ExecuteUpdateAsync(s => s.SetProperty(e => e.QuantityAfter, 99))));
        await Assert.ThrowsAnyAsync<Exception>(() => _factory.WithDbAsync(db =>
            db.SubscriptionChangeLog.Where(e => e.OrganizationId == seed.OrgId).ExecuteDeleteAsync()));
        Assert.Single(await LogAsync(seed.OrgId));
    }

    // ---------------------------------------------------------------- self-service direct execution

    [Fact]
    public async Task DirectExecution_AppliesTheCustomerAdminsChange_WithoutThePartner()
    {
        // PROV-AUTO-03: threshold 10, so cancelling the 12 licenses below still needs the partner.
        Create(direct: true, extra: new() { ["PartnerCenter:Writes:SelfServiceDirectCancellationMaxQuantity"] = "10" });
        var seed = await SeedAsync(10);
        var order = await RequestChangeAsync(seed, 12);

        Assert.True(order.SelfServiceApproved);
        Assert.Equal(OrderStatus.Provisioning, order.Status);
        Assert.Null(order.PartnerReviewedBy);
        var op = await WaitForOperationAsync(order.Id);
        Assert.Equal((ProvisioningStatus.Succeeded, ProvisioningTrigger.SelfService), (op.Status, op.Trigger));
        Assert.Equal(12, (await SubscriptionAsync(seed.SubscriptionId)).Quantity);
        var log = await LogAsync(seed.OrgId);
        Assert.Contains(log, e => e.Source == ChangeSource.SelfServicePortal && e.Result == ChangeResult.Sent && e.ActorName == "Test User");
        Assert.Single(log, e => e.Result == ChangeResult.Applied && e.OrderId == order.Id);
        // The operation is saved before the order leaves "Provisioning" (a separate save): wait for it, or the next request
        // still sees a change in progress (409).
        await WaitForOrderSettledAsync(order.Id);

        // A second change while nothing is pending, then a reduction: the same guards (one at a time, the window) still hold.
        var cancel = await As(_customerAdmin).PostAsync($"/api/v1/organizations/{seed.OrgId}/subscriptions/{seed.SubscriptionId}/cancellation", null);
        var cancelled = (await cancel.Content.ReadFromJsonAsync<OrderDto>(Json))!;
        // Above the threshold (PROV-AUTO-03) a cancellation is not executed by the customer's own confirmation; the partner approves it.
        Assert.False(cancelled.SelfServiceApproved);
        Assert.Equal((OrderStatus.PendingPartnerReview, ProvisioningErrorCodes.CancellationNeedsPartnerApproval), (cancelled.Status, cancelled.SelfServiceHoldCode));
        Assert.Equal("active", (await SubscriptionAsync(seed.SubscriptionId)).Status);
        Assert.DoesNotContain(_factory.PartnerCenter.Writes, w => w.Body?.Contains("\"deleted\"", StringComparison.Ordinal) == true);
        await ApproveAsync(cancelled);
        await WaitForOperationAsync(cancelled.Id);
        Assert.Equal("deleted", (await SubscriptionAsync(seed.SubscriptionId)).Status);
    }

    [Fact]
    public async Task DirectExecution_KeepsEveryGuard_AndFallsBackToThePartnersReview()
    {
        Create(direct: true, allowlisted: false);
        var seed = await SeedAsync(10);
        var held = await RequestChangeAsync(seed, 12);
        Assert.Equal(OrderStatus.PendingPartnerReview, held.Status);
        Assert.False(held.SelfServiceApproved);
        Assert.Equal(ProvisioningErrorCodes.TenantNotAllowed, held.SelfServiceHoldCode);
        Assert.Empty(_factory.PartnerCenter.Writes);

        // One pending change blocks another, as before.
        var second = await As(_customerAdmin).PostAsJsonAsync($"/api/v1/organizations/{seed.OrgId}/subscriptions/{seed.SubscriptionId}/quantity-change",
            new SubscriptionQuantityChangeRequest(13, true), Json);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        // Purchase terms are still required for increases.
        var other = await SeedAsync(5, "pc-sub-2", Guid.NewGuid());
        var noTerms = await As(_customerAdmin).PostAsJsonAsync($"/api/v1/organizations/{other.OrgId}/subscriptions/{other.SubscriptionId}/quantity-change",
            new SubscriptionQuantityChangeRequest(6, false), Json);
        Assert.Equal(HttpStatusCode.BadRequest, noTerms.StatusCode);
    }

    [Fact]
    public async Task DirectExecution_CustomerUsersRequest_RunsWhenTheirAdminApproves()
    {
        Create(direct: true);
        var seed = await SeedAsync(10);
        var order = await RequestChangeAsync(seed, 11, _customerUser);
        Assert.Equal(OrderStatus.PendingCustomerApproval, order.Status);
        Assert.Empty(_factory.PartnerCenter.Writes);

        var approved = await As(_customerAdmin).PostAsJsonAsync($"/api/v1/organizations/{seed.OrgId}/orders/{order.Id}/customer-approval",
            new OrderActionRequest(order.ConcurrencyStamp, null), Json);
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        Assert.True((await approved.Content.ReadFromJsonAsync<OrderDto>(Json))!.SelfServiceApproved);
        Assert.Equal(ProvisioningStatus.Succeeded, (await WaitForOperationAsync(order.Id)).Status);
        Assert.Equal(11, (await SubscriptionAsync(seed.SubscriptionId)).Quantity);
    }

    [Fact]
    public async Task DirectExecution_IsOffByDefault_AndInDryRun()
    {
        Create(direct: false);
        var seed = await SeedAsync(10);
        var order = await RequestChangeAsync(seed, 12);
        Assert.Equal(OrderStatus.PendingPartnerReview, order.Status);
        Assert.Null(order.SelfServiceHoldCode);
        Assert.Empty(_factory.PartnerCenter.Writes);
        _factory.Dispose();

        Create(direct: true, mode: "DryRun");
        seed = await SeedAsync(10);
        order = await RequestChangeAsync(seed, 12);
        Assert.Equal(OrderStatus.PendingPartnerReview, order.Status);
        Assert.Equal(ProvisioningErrorCodes.WriteDryRun, order.SelfServiceHoldCode);
        Assert.Empty(_factory.PartnerCenter.Writes);
    }

    // ---------------------------------------------------------------- PROV-AUTO-03: an active self-service portal authorizes its customer

    private static readonly Dictionary<string, string> PortalsAllowed = new() { ["PartnerCenter:Writes:AllowActiveSelfServicePortals"] = "true" };

    private Task<bool> EffectiveAllowlistAsync(Guid tenant) =>
        _factory.Services.GetRequiredService<IPartnerCenterWriteAllowlist>().IsAllowedAsync(tenant, CancellationToken.None);

    private Task SetOrganizationStatusAsync(Guid orgId, OrganizationStatus status) => _factory.WithDbAsync(async db =>
    {
        (await db.Organizations.SingleAsync(o => o.Id == orgId)).Status = status;
        return await db.SaveChangesAsync();
    });

    [Fact]
    public async Task PortalAllowlist_ActivePortal_ExecutesDirectly_AndCancellationsStillWaitForThePartner()
    {
        // The tenant is NOT in PartnerCenter:Writes:TenantAllowlist: only its active self-service portal authorizes it.
        Create(direct: true, allowlisted: false, extra: new(PortalsAllowed) { ["PartnerCenter:Writes:SelfServiceDirectCancellationMaxQuantity"] = "10" });
        var seed = await SeedAsync(10);
        Assert.True(await EffectiveAllowlistAsync(_tenant));

        var status = (await As(_customerAdmin).GetFromJsonAsync<SubscriptionSyncStatusDto>($"/api/v1/organizations/{seed.OrgId}/subscriptions/sync-status", Json))!;
        Assert.True(status.SelfServiceDirect);

        var order = await RequestChangeAsync(seed, 12);
        Assert.True(order.SelfServiceApproved);
        Assert.Equal(OrderStatus.Provisioning, order.Status);
        var op = await WaitForOperationAsync(order.Id);
        // The last line of defence (WriteGuardHandler) let the PATCH through for this customer as well.
        Assert.Equal((ProvisioningStatus.Succeeded, ProvisioningTrigger.SelfService), (op.Status, op.Trigger));
        Assert.Contains(_factory.PartnerCenter.Writes, w => w.PathAndQuery.Contains(_tenant.ToString(), StringComparison.OrdinalIgnoreCase));
        Assert.Equal(12, (await SubscriptionAsync(seed.SubscriptionId)).Quantity);
        await WaitForOrderSettledAsync(order.Id);

        // Above the direct-cancellation threshold (12 > 10) the cancellation waits for the partner, whose approval provisions it.
        var cancel = await As(_customerAdmin).PostAsync($"/api/v1/organizations/{seed.OrgId}/subscriptions/{seed.SubscriptionId}/cancellation", null);
        var cancelled = (await cancel.Content.ReadFromJsonAsync<OrderDto>(Json))!;
        Assert.False(cancelled.SelfServiceApproved);
        Assert.Equal((OrderStatus.PendingPartnerReview, ProvisioningErrorCodes.CancellationNeedsPartnerApproval), (cancelled.Status, cancelled.SelfServiceHoldCode));
        Assert.DoesNotContain(_factory.PartnerCenter.Writes, w => w.Body?.Contains("\"deleted\"", StringComparison.Ordinal) == true);
        await ApproveAsync(cancelled);
        Assert.Equal(ProvisioningTrigger.AutoOnApproval, (await WaitForOperationAsync(cancelled.Id)).Trigger);
        Assert.Equal("deleted", (await SubscriptionAsync(seed.SubscriptionId)).Status);
    }

    [Fact]
    public async Task PortalAllowlist_SuspendedPortal_IsNotAllowed_UnlessTheVariableHasIt()
    {
        Create(direct: true, allowlisted: false, extra: PortalsAllowed);
        var seed = await SeedAsync(10);
        var order = await RequestChangeAsync(seed, 12, _customerUser); // waits for the customer admin: nothing sent yet
        Assert.Empty(_factory.PartnerCenter.Writes);

        await SetOrganizationStatusAsync(seed.OrgId, OrganizationStatus.Suspended);
        Assert.False(await EffectiveAllowlistAsync(_tenant));
        var readiness = (await As(_platformAdmin).GetFromJsonAsync<ProvisioningReadinessDto>(
            $"/api/v1/organizations/{seed.OrgId}/orders/{order.Id}/provisioning/readiness", Json))!;
        Assert.Equal((false, ProvisioningErrorCodes.TenantNotAllowed), (readiness.LiveAllowed, readiness.BlockedCode));
        var mode = (await As(_operator).GetFromJsonAsync<PartnerCenterWriteModeDto>("/api/v1/partner-center/write-mode", Json))!;
        Assert.Equal((true, 1, 0, 1), (mode.AllowActiveSelfServicePortals, mode.ConfiguredTenants, mode.ActivePortalTenants, mode.AllowlistedTenants));

        // Reactivated: authorized again at once (nothing is cached).
        await SetOrganizationStatusAsync(seed.OrgId, OrganizationStatus.Active);
        Assert.True(await EffectiveAllowlistAsync(_tenant));
        mode = (await As(_operator).GetFromJsonAsync<PartnerCenterWriteModeDto>("/api/v1/partner-center/write-mode", Json))!;
        Assert.Equal((1, 1, 2), (mode.ConfiguredTenants, mode.ActivePortalTenants, mode.AllowlistedTenants));
        _factory.Dispose();

        // A tenant in the variable stays allowed even with its portal suspended.
        Create(direct: true, allowlisted: true, extra: PortalsAllowed);
        seed = await SeedAsync(10);
        await SetOrganizationStatusAsync(seed.OrgId, OrganizationStatus.Suspended);
        Assert.True(await EffectiveAllowlistAsync(_tenant));
    }

    [Fact]
    public async Task PortalAllowlist_FlagOff_OnlyTheVariable_AndAnUnusedPortalNeverAuthorizes()
    {
        Create(direct: true, allowlisted: false);
        var seed = await SeedAsync(10);
        Assert.False(await EffectiveAllowlistAsync(_tenant));
        var held = await RequestChangeAsync(seed, 12);
        Assert.Equal((OrderStatus.PendingPartnerReview, ProvisioningErrorCodes.TenantNotAllowed), (held.Status, held.SelfServiceHoldCode));
        await ApproveAsync(held);
        Assert.Equal(OrderStatus.Approved, (await _factory.WithDbAsync(db => db.Orders.AsNoTracking().SingleAsync(o => o.Id == held.Id))).Status);
        Assert.Empty(_factory.PartnerCenter.Writes);
        var mode = (await As(_operator).GetFromJsonAsync<PartnerCenterWriteModeDto>("/api/v1/partner-center/write-mode", Json))!;
        Assert.Equal((false, 1, 0, 1), (mode.AllowActiveSelfServicePortals, mode.ConfiguredTenants, mode.ActivePortalTenants, mode.AllowlistedTenants));
        _factory.Dispose();

        // With the flag on, an Active organization whose portal was never used (no access registered) is not authorized.
        Create(direct: true, allowlisted: false, extra: PortalsAllowed);
        var unused = Guid.NewGuid();
        await _factory.WithDbAsync(async db =>
        {
            db.Organizations.Add(new Organization { Name = "Sin portal " + Guid.NewGuid(), CountryCode = "CO", PartnerCenterTenantId = unused });
            return await db.SaveChangesAsync();
        });
        Assert.False(await EffectiveAllowlistAsync(unused));
    }

    // ---------------------------------------------------------------- CHANGELOG-APPLIED-01: "Aplicado" once Microsoft shows it

    private async Task<(OrderDto Order, ProvisioningOperation Op)> IncreaseAcceptedAsync(Seeded seed, int to, int visibleAfterReads)
    {
        _factory.PartnerCenter.PatchReturnsAccepted = true;
        _factory.PartnerCenter.AcceptedPatchVisibleAfterReads = visibleAfterReads;
        var order = await RequestChangeAsync(seed, to);
        Assert.Equal(OrderStatus.Provisioning, order.Status); // self-service direct execution, as in Alber's test in dev
        var op = await WaitForOperationAsync(order.Id);
        Assert.Equal(ProvisioningStatus.Accepted, op.Status);
        return (order, op);
    }

    private async Task<List<SubscriptionChangeLogEntry>> OrderLogAsync(Guid orgId, Guid orderId) =>
        (await LogAsync(orgId)).Where(e => e.OrderId == orderId).ToList();

    private Task<ProvisioningOperation> OperationAsync(Guid id) =>
        _factory.WithDbAsync(db => db.ProvisioningOperations.AsNoTracking().SingleAsync(p => p.Id == id));

    private static void AssertSentAndApplied(List<SubscriptionChangeLogEntry> log, ProvisioningOperation op, OrderDto order, int before, int after, ChangeSource confirmer)
    {
        var requested = Assert.Single(log, e => e.Result == ChangeResult.Requested);
        var sent = Assert.Single(log, e => e.Result == ChangeResult.Sent);
        var applied = Assert.Single(log, e => e.Result == ChangeResult.Applied);
        // Solicitado: the user, with the requested quantity.
        Assert.Equal((before, after, ChangeAction.Increase), (requested.QuantityBefore, requested.QuantityAfter, requested.Action));
        // Enviado a Microsoft: the requested quantity, never the value read before Microsoft applied it; same person and role.
        Assert.Equal((before, after, "partner-center-accepted"), (sent.QuantityBefore, sent.QuantityAfter, sent.ResultCode));
        Assert.Equal((requested.ActorObjectId, requested.ActorName, requested.ActorRole), (sent.ActorObjectId, sent.ActorName, sent.ActorRole));
        Assert.Equal(op.RequestId.ToString(), sent.PartnerCenterRequestId);
        Assert.Null(sent.IpAddress);
        // Aplicado: the process that read Microsoft, the real before and the confirmed after, and the same references as the send.
        Assert.Equal((confirmer, ChangeActorRole.System), (applied.Source, applied.ActorRole));
        Assert.Equal((before, after, "active", "active"), (applied.QuantityBefore, applied.QuantityAfter, applied.StatusBefore, applied.StatusAfter));
        Assert.Equal((sent.OrderId, sent.OrderNumber, sent.CorrelationId, sent.PartnerCenterRequestId),
            (applied.OrderId, applied.OrderNumber, applied.CorrelationId, applied.PartnerCenterRequestId));
        Assert.Equal(order.Number, applied.OrderNumber);
        Assert.Equal($"Aplicado en Microsoft: {before} → {after} licencias", applied.Detail);
        Assert.Equal(ChangeLog.AppliedKey(op.Id), applied.IdempotencyKey);
        Assert.True(applied.OccurredAtMs > sent.OccurredAtMs);
        Assert.DoesNotContain(log, e => e.Result is ChangeResult.NotConfirmed or ChangeResult.Detected or ChangeResult.Pending or ChangeResult.Succeeded);
    }

    [Fact]
    public async Task Increase_SentThenApplied_ByTheReconciler_OnceMicrosoftShowsIt()
    {
        Create(direct: true);
        var seed = await SeedAsync(1);
        var (order, op) = await IncreaseAcceptedAsync(seed, 2, visibleAfterReads: 2);

        // Right after the write: "Solicitado" and "Enviado a Microsoft" (1 → 2), nothing applied yet.
        var early = await OrderLogAsync(seed.OrgId, order.Id);
        Assert.Equal(2, early.Count);
        Assert.Equal((1, 2), (early.Single(e => e.Result == ChangeResult.Sent).QuantityBefore, early.Single(e => e.Result == ChangeResult.Sent).QuantityAfter));

        var reconciler = _factory.Services.GetRequiredService<PendingChangesReconciler>();
        _clock.Now = _clock.Now.AddSeconds(31);
        Assert.Equal(0, await reconciler.RunOnceAsync(default)); // Microsoft still shows 1
        Assert.DoesNotContain(await OrderLogAsync(seed.OrgId, order.Id), e => e.Result == ChangeResult.Applied);
        _clock.Now = _clock.Now.AddSeconds(61);
        Assert.Equal(1, await reconciler.RunOnceAsync(default));

        AssertSentAndApplied(await OrderLogAsync(seed.OrgId, order.Id), op, order, 1, 2, ChangeSource.PendingReconciler);
        Assert.Equal(ProvisioningStatus.Succeeded, (await OperationAsync(op.Id)).Status);

        // Every later confirmer finds it settled: no second "Aplicado", nothing written to Partner Center.
        _clock.Now = _clock.Now.AddMinutes(30);
        Assert.Equal(0, await reconciler.RunOnceAsync(default));
        _factory.PartnerCenter.Subscriptions[_tenant] = [FakePartnerCenter.Subscription("pc-sub-1", "Microsoft 365 Business Standard", 2)];
        var refresh = await As(_customerAdmin).PostAsync($"/api/v1/organizations/{seed.OrgId}/subscriptions/refresh", null);
        Assert.Equal(HttpStatusCode.Accepted, refresh.StatusCode);
        await WaitForSyncsAsync();
        Assert.Single(await OrderLogAsync(seed.OrgId, order.Id), e => e.Result == ChangeResult.Applied);
        Assert.DoesNotContain(await LogAsync(seed.OrgId), e => e.Result == ChangeResult.Detected);
        Assert.Single(_factory.PartnerCenter.Writes);
    }

    [Fact]
    public async Task Increase_ConfirmedFirstByTheCustomersRefresh_IsAppliedOnce_AndTheReconcilerStops()
    {
        Create(direct: true);
        var seed = await SeedAsync(1);
        var (order, op) = await IncreaseAcceptedAsync(seed, 2, visibleAfterReads: 1);
        _factory.PartnerCenter.CompleteAcceptedPatches();
        _factory.PartnerCenter.Subscriptions[_tenant] = [FakePartnerCenter.Subscription("pc-sub-1", "Microsoft 365 Business Standard", 2)];

        var refresh = await As(_customerAdmin).PostAsync($"/api/v1/organizations/{seed.OrgId}/subscriptions/refresh", null);
        Assert.Equal(HttpStatusCode.Accepted, refresh.StatusCode);
        await WaitForSyncsAsync();

        AssertSentAndApplied(await OrderLogAsync(seed.OrgId, order.Id), op, order, 1, 2, ChangeSource.CustomerRefresh);
        var settled = await OperationAsync(op.Id);
        Assert.Equal(ProvisioningStatus.Succeeded, settled.Status);
        Assert.Null(settled.SourceCheckDueAtMs);
        Assert.NotNull(settled.SourceConfirmedAt);
        // The reconciler has nothing left to read.
        var reads = SubscriptionReads("pc-sub-1");
        _clock.Now = _clock.Now.AddMinutes(5);
        Assert.Equal(0, await _factory.Services.GetRequiredService<PendingChangesReconciler>().RunOnceAsync(default));
        Assert.Equal(reads, SubscriptionReads("pc-sub-1"));
        Assert.Single(await OrderLogAsync(seed.OrgId, order.Id), e => e.Result == ChangeResult.Applied);
    }

    [Fact]
    public async Task Increase_ConfirmedByTheReconcilerAndASyncAtTheSameTime_HasOneApplied()
    {
        Create(direct: true);
        var seed = await SeedAsync(1);
        var (order, op) = await IncreaseAcceptedAsync(seed, 2, visibleAfterReads: 1);
        _factory.PartnerCenter.CompleteAcceptedPatches();
        _factory.PartnerCenter.Subscriptions[_tenant] = [FakePartnerCenter.Subscription("pc-sub-1", "Microsoft 365 Business Standard", 2)];
        _clock.Now = _clock.Now.AddSeconds(31);

        // Two processes (as on two replicas) read Microsoft and confirm the same operation concurrently.
        var reconciler = _factory.Services.GetRequiredService<PendingChangesReconciler>();
        async Task SyncAsync()
        {
            using var scope = _factory.Services.CreateScope();
            var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<CspCommerce.Api.Persistence.AppDbContext>>();
            await using var db = new CspCommerce.Api.Persistence.AppDbContext(options, new CspCommerce.Api.Security.SystemActor("test-sync"), _clock);
            await scope.ServiceProvider.GetRequiredService<PartnerCenterSyncService>()
                .SyncSubscriptionsAsync(db, "test-sync", SubscriptionSyncTarget.Organization(seed.OrgId), default);
        }
        await Task.WhenAll(Task.Run(() => reconciler.RunOnceAsync(default)), Task.Run(SyncAsync), Task.Run(SyncAsync));
        _clock.Now = _clock.Now.AddMinutes(3); // a claim left by a reconciler that lost the race expires
        await reconciler.RunOnceAsync(default);
        await SyncAsync();

        var log = await OrderLogAsync(seed.OrgId, order.Id);
        var applied = Assert.Single(log, e => e.Result == ChangeResult.Applied);
        Assert.Contains(applied.Source, new[] { ChangeSource.PendingReconciler, ChangeSource.PartnerCenterSync });
        Assert.Equal((1, 2), (applied.QuantityBefore, applied.QuantityAfter));
        Assert.DoesNotContain(await LogAsync(seed.OrgId), e => e.Result == ChangeResult.Detected);
        var settled = await OperationAsync(op.Id);
        Assert.Equal((ProvisioningStatus.Succeeded, (long?)null), (settled.Status, settled.SourceCheckDueAtMs));
    }

    [Fact]
    public async Task Applied_IsUniquePerOperation_EvenWhenTwoContextsConfirmIt()
    {
        Create(direct: true);
        var seed = await SeedAsync(1);
        var (_, op) = await IncreaseAcceptedAsync(seed, 2, visibleAfterReads: 1);

        // Two replicas load the operation before either saves: the second save loses (concurrency stamp).
        using var scope = _factory.Services.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<CspCommerce.Api.Persistence.AppDbContext>>();
        await using var a = new CspCommerce.Api.Persistence.AppDbContext(options, new CspCommerce.Api.Security.SystemActor("replica-a"), _clock);
        await using var b = new CspCommerce.Api.Persistence.AppDbContext(options, new CspCommerce.Api.Security.SystemActor("replica-b"), _clock);
        async Task<bool> ConfirmAsync(CspCommerce.Api.Persistence.AppDbContext db, ChangeSource source)
        {
            var tracked = await db.ProvisioningOperations.SingleAsync(p => p.Id == op.Id);
            var line = await db.OrderLines.SingleAsync(l => l.Id == tracked.OrderLineId);
            var sub = await db.CustomerSubscriptions.AsNoTracking().SingleAsync(s => s.Id == seed.SubscriptionId);
            sub.Quantity = 2;
            return await ChangeLog.ConfirmAppliedAsync(db, tracked, line, sub, source, _clock.Now, default);
        }
        Assert.True(await ConfirmAsync(a, ChangeSource.PendingReconciler));
        Assert.True(await ConfirmAsync(b, ChangeSource.PartnerCenterSync));
        await a.SaveChangesAsync();
        await Assert.ThrowsAnyAsync<DbUpdateException>(() => b.SaveChangesAsync());

        // Even a writer that does not touch the operation cannot add a second "Aplicado": the key is unique.
        await Assert.ThrowsAnyAsync<DbUpdateException>(() => _factory.WithDbAsync(async db =>
        {
            db.SubscriptionChangeLog.Add(new SubscriptionChangeLogEntry
            {
                OccurredAt = _clock.Now,
                OccurredAtMs = _clock.Now.ToUnixTimeMilliseconds(),
                OrganizationId = seed.OrgId,
                ActorRole = ChangeActorRole.System,
                Source = ChangeSource.PartnerCenterSync,
                Action = ChangeAction.Increase,
                Result = ChangeResult.Applied,
                IdempotencyKey = ChangeLog.AppliedKey(op.Id),
            });
            return await db.SaveChangesAsync();
        }));
        Assert.Single(await LogAsync(seed.OrgId), e => e.Result == ChangeResult.Applied);
    }

    [Fact]
    public async Task Increase_NotShownWithinTheWindow_IsNotConfirmedOnce_ThenAppliedWhenASyncSeesIt()
    {
        Create(direct: true, extra: new() { ["PartnerCenter:OnlineSync:PendingMaxAge"] = "00:02:00" });
        var seed = await SeedAsync(1);
        var (order, op) = await IncreaseAcceptedAsync(seed, 2, visibleAfterReads: 100);
        var reconciler = _factory.Services.GetRequiredService<PendingChangesReconciler>();

        _clock.Now = _clock.Now.AddSeconds(31);
        Assert.Equal(0, await reconciler.RunOnceAsync(default)); // within the window: nothing logged
        Assert.DoesNotContain(await OrderLogAsync(seed.OrgId, order.Id), e => e.Result == ChangeResult.NotConfirmed);
        _clock.Now = _clock.Now.AddMinutes(3);
        Assert.Equal(0, await reconciler.RunOnceAsync(default));
        _clock.Now = _clock.Now.AddMinutes(30);
        Assert.Equal(0, await reconciler.RunOnceAsync(default));

        var log = await OrderLogAsync(seed.OrgId, order.Id);
        var notConfirmed = Assert.Single(log, e => e.Result == ChangeResult.NotConfirmed);
        Assert.Equal((ChangeSource.PendingReconciler, 1, 1), (notConfirmed.Source, notConfirmed.QuantityBefore, notConfirmed.QuantityAfter));
        Assert.Equal("No confirmado en Microsoft tras 2 minutos: Microsoft muestra 1 licencia (se esperaban 2). La sincronización periódica sigue comprobándolo.",
            notConfirmed.Detail);
        Assert.Equal(op.RequestId.ToString(), notConfirmed.PartnerCenterRequestId);
        Assert.DoesNotContain(log, e => e.Result == ChangeResult.Applied);
        Assert.Null((await OperationAsync(op.Id)).SourceCheckDueAtMs);

        // Later Microsoft shows it: the periodic sync records "Aplicado" (not a change detected in Microsoft).
        _factory.PartnerCenter.CompleteAcceptedPatches();
        _factory.PartnerCenter.Subscriptions[_tenant] = [FakePartnerCenter.Subscription("pc-sub-1", "Microsoft 365 Business Standard", 2)];
        var started = await As(_operator).PostAsync("/api/v1/partner-center/sync/subscriptions", null);
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        await WaitForSyncsAsync();
        log = await OrderLogAsync(seed.OrgId, order.Id);
        var applied = Assert.Single(log, e => e.Result == ChangeResult.Applied);
        Assert.Equal((ChangeSource.PartnerCenterSync, 1, 2), (applied.Source, applied.QuantityBefore, applied.QuantityAfter));
        Assert.Single(log, e => e.Result == ChangeResult.NotConfirmed);
        Assert.DoesNotContain(await LogAsync(seed.OrgId), e => e.Result == ChangeResult.Detected);
    }

    [Fact]
    public async Task Sync_MicrosoftReportsDeleted_IsDetectedNotACancellation()
    {
        Create();
        var seed = await SeedAsync(1);
        _factory.PartnerCenter.Subscriptions[_tenant] = [FakePartnerCenter.Subscription("pc-sub-1", "Microsoft 365 Business Standard", 1, "deleted")];
        var started = await As(_operator).PostAsync("/api/v1/partner-center/sync/subscriptions", null);
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        await WaitForSyncsAsync();

        var row = Assert.Single(await LogAsync(seed.OrgId));
        Assert.Equal((ChangeAction.StatusChange, ChangeResult.Detected, ChangeLog.DetectedDeletedCode), (row.Action, row.Result, row.ResultCode));
        Assert.Equal(("active", "deleted", 1, 1), (row.StatusBefore, row.StatusAfter, row.QuantityBefore, row.QuantityAfter));
        Assert.StartsWith("Detectado en Microsoft: eliminada", row.Detail);
        Assert.Empty(_factory.PartnerCenter.Writes); // the sync only reads
    }

    [Fact]
    public async Task ChangeLog_GroupsAnOrdersSteps_AndExportsTheirLabels()
    {
        Create(direct: true);
        var seed = await SeedAsync(1);
        _factory.PartnerCenter.AcceptedPatchVisibleAfterReads = 0;
        var order = await RequestChangeAsync(seed, 2);
        await WaitForOperationAsync(order.Id);

        var steps = (await As(_operator).GetFromJsonAsync<PagedResult<SubscriptionChangeLogDto>>(
            $"/api/v1/subscription-changes?order={order.Number}", Json))!;
        Assert.Equal([ChangeResult.Applied, ChangeResult.Sent, ChangeResult.Requested], steps.Items.Select(i => i.Result).ToArray());
        Assert.Equal(3, (await As(_operator).GetFromJsonAsync<PagedResult<SubscriptionChangeLogDto>>(
            $"/api/v1/subscription-changes?order={order.Id}", Json))!.TotalCount);

        var es = await (await As(_operator).GetAsync($"/api/v1/subscription-changes/export?order={order.Number}")).Content.ReadAsStringAsync();
        var lines = es.TrimStart('\uFEFF').Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains(",result,resultValue,resultCode,", lines[0]);
        Assert.Contains(",Aplicado,Applied,partner-center-confirmed,", lines[1]);
        Assert.Contains(",Enviado a Microsoft,Sent,", lines[2]);
        Assert.Contains(",Solicitado,Requested,", lines[3]);
        Assert.Contains("Aplicado en Microsoft: 1 → 2 licencias", lines[1]);
        var en = await (await As(_operator).GetAsync($"/api/v1/subscription-changes/export?order={order.Number}&lang=en")).Content.ReadAsStringAsync();
        Assert.Contains(",Sent to Microsoft,Sent,", en);
        Assert.Equal("No confirmado", OnlineSyncEndpoints.ResultLabel(ChangeResult.NotConfirmed));
        Assert.Equal("Rechazado", OnlineSyncEndpoints.ResultLabel(ChangeResult.Rejected));
        Assert.Equal("Error", OnlineSyncEndpoints.ResultLabel(ChangeResult.Failed));
    }

    [Fact]
    public async Task PartnerAdminActingInTheCustomerPortal_KeepsOneRoleOnEveryRowOfTheOrder()
    {
        Create(direct: true);
        var seed = await SeedAsync(1, admin: _platformAdmin);
        _factory.PartnerCenter.PatchReturnsAccepted = true;
        var order = await RequestChangeAsync(seed, 2, _platformAdmin);
        await WaitForOperationAsync(order.Id);

        var log = await OrderLogAsync(seed.OrgId, order.Id);
        var requested = Assert.Single(log, e => e.Result == ChangeResult.Requested);
        var sent = Assert.Single(log, e => e.Result == ChangeResult.Sent);
        // One row per step (Solicitado with IP and user agent, Enviado with the MS-RequestId), and the same person and role on both.
        Assert.Equal(ChangeActorRole.Admin, requested.ActorRole);
        Assert.Equal((requested.ActorObjectId, requested.ActorRole), (sent.ActorObjectId, sent.ActorRole));
        Assert.Null(requested.PartnerCenterRequestId);
        Assert.NotNull(sent.PartnerCenterRequestId);
        Assert.Equal((1, 2), (sent.QuantityBefore, sent.QuantityAfter));
    }

    private async Task WaitForSyncsAsync()
    {
        for (var i = 0; i < 200 && await _factory.WithDbAsync(db => db.SyncRuns.AnyAsync(r => r.Status == SyncStatus.Pending || r.Status == SyncStatus.Running)); i++)
        {
            await Task.Delay(50);
        }
    }
}
