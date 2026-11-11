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
        var requested = Assert.Single(log, e => e.Result == ChangeResult.Pending && e.Source == ChangeSource.SelfServicePortal);
        Assert.Equal(ChangeAction.Increase, requested.Action);
        Assert.Equal((10, 12), (requested.QuantityBefore, requested.QuantityAfter));
        Assert.Equal(_customerAdmin.ObjectId, requested.ActorObjectId);
        Assert.Equal(("Test User", "test.user@example.test", ChangeActorRole.Customer), (requested.ActorName, requested.ActorUpn, requested.ActorRole));
        Assert.Equal(order.Number, requested.OrderNumber);
        var result = Assert.Single(log, e => e.Source == ChangeSource.AutoProvisioning);
        Assert.Equal((ChangeResult.Succeeded, 10, 12), (result.Result, result.QuantityBefore, result.QuantityAfter));
        Assert.Equal(op.RequestId.ToString(), result.PartnerCenterRequestId);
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
        Assert.Contains(await LogAsync(seed.OrgId), e => e.Action == ChangeAction.Cancellation && e.Result == ChangeResult.Succeeded && e.StatusAfter == "deleted");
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
        Assert.Contains(await LogAsync(seed.OrgId), e => e.Result == ChangeResult.Pending && e.ResultCode == "partner-center-not-reflected");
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
        Assert.Contains(await LogAsync(seed.OrgId), e => e.Action == ChangeAction.Purchase && e.Result == ChangeResult.Succeeded);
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
        Assert.Contains(log, e => e.Result == ChangeResult.Pending && e.ResultCode == "partner-center-accepted");
        Assert.Contains(log, e => e.Result == ChangeResult.Succeeded && e.QuantityAfter == 12);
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
            $"/api/v1/subscription-changes?organizationId={seed.OrgId}&action=Increase&source=SelfServicePortal&result=Pending&user=test.user", Json))!;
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
        Create(direct: true);
        var seed = await SeedAsync(10);
        var order = await RequestChangeAsync(seed, 12);

        Assert.True(order.SelfServiceApproved);
        Assert.Equal(OrderStatus.Provisioning, order.Status);
        Assert.Null(order.PartnerReviewedBy);
        var op = await WaitForOperationAsync(order.Id);
        Assert.Equal((ProvisioningStatus.Succeeded, ProvisioningTrigger.SelfService), (op.Status, op.Trigger));
        Assert.Equal(12, (await SubscriptionAsync(seed.SubscriptionId)).Quantity);
        var log = await LogAsync(seed.OrgId);
        Assert.Contains(log, e => e.Source == ChangeSource.SelfServicePortal && e.Result == ChangeResult.Succeeded && e.ActorName == "Test User");

        // A second change while nothing is pending, then a reduction: the same guards (one at a time, the window) still hold.
        var cancel = await As(_customerAdmin).PostAsync($"/api/v1/organizations/{seed.OrgId}/subscriptions/{seed.SubscriptionId}/cancellation", null);
        var cancelled = (await cancel.Content.ReadFromJsonAsync<OrderDto>(Json))!;
        Assert.True(cancelled.SelfServiceApproved);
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
}
