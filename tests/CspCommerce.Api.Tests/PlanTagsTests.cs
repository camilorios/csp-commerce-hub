using System.Net;
using System.Net.Http.Json;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Marketplace;
using CspCommerce.Api.PartnerCenter;
using CspCommerce.Api.Provisioning;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.Tests;

/// <summary>
/// PLAN-TAGS-01: the plan of a customer is the Hub's enrollment plus its «&lt;Tecnología&gt; = &lt;Plan&gt;» tags in Partner Center,
/// in both directions. «Plan-*» and every other tag are ignored.
/// </summary>
public sealed class PlanTagsTests : IDisposable
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;
    private static readonly DateTimeOffset Now = new(2026, 10, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly Guid _tenant = Guid.NewGuid();
    private readonly SettableTimeProvider _clock = new(Now);
    private readonly ApiFactory _factory;

    public PlanTagsTests() => _factory = new ApiFactory
    {
        Clock = _clock,
        Settings = new() { ["PartnerCenter:CustomerTagsReadParallelism"] = "5" },
    };

    public void Dispose() => _factory.Dispose();

    // ---------- parser ----------

    [Theory]
    [InlineData("M365 = Enterprise", ManagedServiceLine.Microsoft365, PlanTagLevel.Enterprise)]
    [InlineData("m365=enterprise", ManagedServiceLine.Microsoft365, PlanTagLevel.Enterprise)]
    [InlineData("  Azure  =  VIP ", ManagedServiceLine.Azure, PlanTagLevel.VIP)]
    [InlineData("AZURE = business", ManagedServiceLine.Azure, PlanTagLevel.Business)]
    [InlineData("M365 =Vip", ManagedServiceLine.Microsoft365, PlanTagLevel.VIP)]
    public void Parser_AcceptsOnlyTechnologyEqualsPlan(string tag, ManagedServiceLine line, PlanTagLevel level)
    {
        Assert.Equal(new PlanTag(line, level), PlanTagParser.Parse(tag));
    }

    [Theory]
    [InlineData("Plan-Enterprise")]
    [InlineData("Plan-VIP")]
    [InlineData("Plan-Business")]
    [InlineData("plan-m365-enterprise")]
    [InlineData("M365 - Enterprise")]
    [InlineData("Microsoft 365 = VIP")]
    [InlineData("M365 = Gold")]
    [InlineData("M365 = Enterprise extra")]
    [InlineData("Cliente estratégico")]
    [InlineData("")]
    [InlineData(null)]
    public void Parser_IgnoresEveryOtherTag_IncludingPlanDash(string? tag)
    {
        Assert.Null(PlanTagParser.Parse(tag));
    }

    [Fact]
    public void ParseAll_TwoLevelsOfOneTechnology_TheHigherWins_AndIsAConflict()
    {
        var parsed = PlanTagParser.ParseAll(["M365 = Business", "m365 = VIP", "Plan-Enterprise", "Azure = Enterprise", "Plan-VIP"]);

        Assert.Equal(new PlanTag(ManagedServiceLine.Microsoft365, PlanTagLevel.VIP), parsed.Plans[ManagedServiceLine.Microsoft365]);
        Assert.Equal(new PlanTag(ManagedServiceLine.Azure, PlanTagLevel.Enterprise), parsed.Plans[ManagedServiceLine.Azure]);
        Assert.Equal(new[] { PlanTagLevel.VIP, PlanTagLevel.Business }, parsed.Conflicts[ManagedServiceLine.Microsoft365].Select(t => t.Level));
        Assert.False(parsed.Conflicts.ContainsKey(ManagedServiceLine.Azure));
        Assert.Empty(PlanTagParser.ParseAll(["Plan-Enterprise", "Plan-VIP"]).Plans);
    }

    [Fact]
    public void Replace_KeepsEveryOtherTag_AndReplacesTheOtherLevelOfTheSameTechnology()
    {
        var result = PlanTagParser.Replace(["Plan-VIP", "M365 = Business", "Azure = VIP", "Cliente Oro"], new PlanTag(ManagedServiceLine.Microsoft365, PlanTagLevel.Enterprise));

        Assert.Equal(new[] { "Plan-VIP", "Azure = VIP", "Cliente Oro", "M365 = Enterprise" }, result);
    }

    // ---------- write guard ----------

    [Fact]
    public void Guard_AllowsOnlyPlanTagsOfTheTechnology_WithTheFlag_LiveMode_AndAllowlistedTenant()
    {
        var writes = new PartnerCenterWriteOptions { CustomerTags = true, Mode = PartnerCenterWriteMode.Live, TenantAllowlist = [_tenant.ToString()] };
        string[] current = ["Cliente Oro", "M365 = Business"];
        string[] desired = ["Cliente Oro", "M365 = Enterprise"];

        Assert.Null(ProvisioningWriteGuard.CheckCustomerTags(writes, _tenant, true, current, desired, ManagedServiceLine.Microsoft365));
        Assert.Contains("CustomerTags is off",
            ProvisioningWriteGuard.CheckCustomerTags(new PartnerCenterWriteOptions { Mode = PartnerCenterWriteMode.Live, TenantAllowlist = [_tenant.ToString()] },
                _tenant, true, current, desired, ManagedServiceLine.Microsoft365));
        Assert.Contains("not Live",
            ProvisioningWriteGuard.CheckCustomerTags(new PartnerCenterWriteOptions { CustomerTags = true, Mode = PartnerCenterWriteMode.DryRun, TenantAllowlist = [_tenant.ToString()] },
                _tenant, true, current, desired, ManagedServiceLine.Microsoft365));
        Assert.Contains("allowlist", ProvisioningWriteGuard.CheckCustomerTags(writes, Guid.NewGuid(), false, current, desired, ManagedServiceLine.Microsoft365));
        Assert.Contains("never read", ProvisioningWriteGuard.CheckCustomerTags(writes, _tenant, true, null, desired, ManagedServiceLine.Microsoft365));
        // Removing a tag that is not a plan tag of this technology is refused.
        Assert.Contains("only the plan tags", ProvisioningWriteGuard.CheckCustomerTags(writes, _tenant, true, current, ["M365 = Enterprise"], ManagedServiceLine.Microsoft365));
        Assert.Contains("only the plan tags", ProvisioningWriteGuard.CheckCustomerTags(writes, _tenant, true, current, ["Cliente Oro", "M365 = Business", "Azure = VIP"], ManagedServiceLine.Microsoft365));
    }

    // ---------- reconciliation ----------

    private sealed class RecordingWriter(bool succeed) : ICustomerTagWriter
    {
        public List<(Guid Tenant, IReadOnlyList<string> Tags)> Calls { get; } = [];

        public Task<CustomerTagWriteResult> ReplaceTagsAsync(Guid customerTenantId, IReadOnlyList<string> tags, string correlationId, CancellationToken ct)
        {
            Calls.Add((customerTenantId, tags));
            return Task.FromResult(succeed ? new CustomerTagWriteResult(true) : new CustomerTagWriteResult(false, "simulated failure"));
        }
    }

    private PlanTagService Service(ICustomerTagWriter? writer = null, PartnerCenterWriteOptions? writes = null) => new(
        writer ?? new UndocumentedCustomerTagWriter(), Options.Create(new PartnerCenterOptions { Writes = writes ?? new PartnerCenterWriteOptions() }),
        Options.Create(new ManagedServicesOptions()), _clock, NullLogger<PlanTagService>.Instance,
        new FakeWriteAllowlist(writes ?? new PartnerCenterWriteOptions()));

    private Task SeedCatalogAsync() => _factory.WithDbAsync(async db =>
    {
        if (await db.CatalogItems.AnyAsync(i => i.Sku == "MS-M365-BUSINESS"))
        {
            return 0;
        }
        var category = new ProductCategory { Name = "Servicios administrados", Slug = "sa-" + Guid.NewGuid().ToString("N")[..8] };
        db.ProductCategories.Add(category);
        db.CatalogItems.AddRange(ManagedServicePlans.Templates.Select(t => new CatalogItem
        {
            Sku = t.Sku,
            Name = t.Name,
            Category = category,
            Kind = CatalogItemKind.ManagedService,
            BillingCycle = "monthly",
            MinQuantity = 1,
            MaxQuantity = 1,
            IsPublished = true,
            PricingModel = CatalogPricingModel.PercentOfStatement,
            ServiceLine = t.ServiceLine,
            PercentOfStatement = t.Percent,
        }));
        return await db.SaveChangesAsync();
    });

    private async Task<Guid> SeedOrgAsync(params string[] tags)
    {
        await SeedCatalogAsync();
        return await _factory.WithDbAsync(async db =>
        {
            var org = new Organization
            {
                Name = "Contoso " + Guid.NewGuid().ToString("N")[..6],
                CountryCode = "GT",
                PartnerCenterTenantId = _tenant,
                PartnerCenterTags = PlanTagParser.Join(tags),
            };
            db.Organizations.Add(org);
            await db.SaveChangesAsync();
            return org.Id;
        });
    }

    private Task SetTagsAsync(Guid orgId, params string[] tags) => _factory.WithDbAsync(async db =>
    {
        (await db.Organizations.SingleAsync(o => o.Id == orgId)).PartnerCenterTags = PlanTagParser.Join(tags);
        return await db.SaveChangesAsync();
    });

    /// <summary>An active plan bought in the portal, as provisioning leaves it.</summary>
    private Task<ManagedPlanEnrollment> PurchasedAsync(Guid orgId, string sku) => _factory.WithDbAsync(async db =>
    {
        var item = await db.CatalogItems.SingleAsync(i => i.Sku == sku);
        var line = new OrderLine { Kind = OrderLineKind.NewSubscription, CatalogItemId = item.Id, Quantity = 1 };
        line.SnapshotItem(item);
        var order = new Order { OrganizationId = orgId, Number = $"ORD-{Guid.NewGuid():N}"[..20], Status = OrderStatus.Provisioned, Lines = [line] };
        db.Orders.Add(order);
        var e = new ManagedPlanEnrollment
        {
            OrganizationId = orgId,
            ServiceLine = item.ServiceLine!.Value,
            CatalogItemId = item.Id,
            PlanName = item.Name,
            Sku = item.Sku,
            PercentOfStatement = item.PercentOfStatement!.Value,
            PercentBase = item.EffectivePercentBase!.Value,
            Status = ManagedPlanEnrollmentStatus.Active,
            Origin = ManagedPlanEnrollmentOrigin.Purchase,
            StartsAt = Now.AddDays(-20),
            SourceOrderLineId = line.Id,
            SourceOrderId = order.Id,
            ConfirmedAt = Now.AddDays(-20),
        };
        db.ManagedPlanEnrollments.Add(e);
        await db.SaveChangesAsync();
        return e;
    });

    private Task<PlanTagReconcileCounts> ReconcileAsync(Guid orgId, PlanTagService? service = null) =>
        _factory.WithDbAsync(db => (service ?? Service()).ReconcileAsync(db, orgId, "test", CancellationToken.None));

    private Task<List<ManagedPlanEnrollment>> EnrollmentsAsync(Guid orgId) =>
        _factory.WithDbAsync(db => db.ManagedPlanEnrollments.AsNoTracking().Where(e => e.OrganizationId == orgId).ToListAsync());

    private Task<List<PlanTagTask>> TasksAsync(Guid orgId) =>
        _factory.WithDbAsync(db => db.PlanTagTasks.AsNoTracking().Where(t => t.OrganizationId == orgId).ToListAsync());

    private Task<List<SubscriptionChangeLogEntry>> LogAsync(Guid orgId) =>
        _factory.WithDbAsync(db => db.SubscriptionChangeLog.AsNoTracking().Where(e => e.OrganizationId == orgId).ToListAsync());

    [Fact]
    public async Task TagWithoutPlan_CreatesPendingEnrollment_FromTheCatalog_NotCharged_AndIsIdempotent()
    {
        var org = await SeedOrgAsync("M365 = Enterprise", "Plan-VIP", "Cliente Oro");

        var first = await ReconcileAsync(org);
        var second = await ReconcileAsync(org);

        var e = Assert.Single(await EnrollmentsAsync(org));
        Assert.Equal((ManagedServiceLine.Microsoft365, ManagedPlanEnrollmentStatus.PendingConfirmation, ManagedPlanEnrollmentOrigin.PartnerCenterTag),
            (e.ServiceLine, e.Status, e.Origin));
        Assert.Equal(("MS-M365-ENTERPRISE", 15m), (e.Sku, e.PercentOfStatement));
        Assert.NotNull(e.TagSeenAt);
        Assert.False(e.IsChargedIn(Now.AddDays(-14), Now.AddDays(16), chargeUnconfirmedBackfill: true));
        Assert.Equal(1, first.Created);
        Assert.Equal((0, 0), (second.Created, second.Notices));
        var task = Assert.Single(await TasksAsync(org));
        Assert.Equal((PlanTagTaskKind.EnrollmentCreated, "M365 = Enterprise"), (task.Kind, task.Tag));
        var log = Assert.Single(await LogAsync(org));
        Assert.Equal((ChangeAction.PlanTagAdded, ChangeResult.Detected, "M365 = Enterprise"), (log.Action, log.Result, log.StatusAfter));
    }

    [Fact]
    public async Task OnlyPlanDashTags_AreIgnored_NoPlanIsCreated()
    {
        var org = await SeedOrgAsync("Plan-Enterprise", "Plan-VIP");

        await ReconcileAsync(org);

        Assert.Empty(await EnrollmentsAsync(org));
        Assert.Empty(await TasksAsync(org));
    }

    [Fact]
    public async Task TagRemoved_EndsThePlanItWasSeenOn_PerEndMode_Audited_WithNotice()
    {
        var org = await SeedOrgAsync("M365 = Enterprise");
        var plan = await PurchasedAsync(org, "MS-M365-ENTERPRISE");
        await ReconcileAsync(org);
        Assert.NotNull((await EnrollmentsAsync(org)).Single().TagSeenAt);

        await SetTagsAsync(org, "Plan-Enterprise");
        var counts = await ReconcileAsync(org);

        var ended = (await EnrollmentsAsync(org)).Single(e => e.Id == plan.Id);
        Assert.Equal(1, counts.Ended);
        Assert.Equal(ManagedPlanEnrollmentStatus.Active, ended.Status);
        Assert.Equal(ManagedPlanEnrollments.EndOfMonth(Now), ended.EndsAt);
        Assert.Contains("«M365 = Enterprise» eliminada", ended.EndReason);
        var log = Assert.Single(await LogAsync(org));
        Assert.Equal((ChangeAction.PlanTagRemoved, ChangeResult.Detected, ChangeSource.PartnerCenterSync), (log.Action, log.Result, log.Source));
        Assert.Contains(await TasksAsync(org), t => t.Kind == PlanTagTaskKind.EnrollmentEnded && t.Status == PlanTagTaskStatus.Open);
    }

    [Fact]
    public async Task PurchasedPlanWhoseTagWasNeverSeen_IsNotEnded()
    {
        var org = await SeedOrgAsync();
        await PurchasedAsync(org, "MS-AZURE-BUSINESS");

        await ReconcileAsync(org);

        var e = Assert.Single(await EnrollmentsAsync(org));
        Assert.Null(e.EndsAt);
        Assert.Null(e.TagSeenAt);
    }

    [Fact]
    public async Task TwoLevelsOfOneTechnology_TheHigherWins_WithNotice_ResolvedWhenFixed()
    {
        var org = await SeedOrgAsync("M365 = Business", "M365 = VIP");

        await ReconcileAsync(org);

        Assert.Equal("MS-M365-VIP", Assert.Single(await EnrollmentsAsync(org)).Sku);
        var conflict = Assert.Single(await TasksAsync(org), t => t.Kind == PlanTagTaskKind.TierConflict);
        Assert.Equal(PlanTagTaskStatus.Open, conflict.Status);
        Assert.Contains("«M365 = VIP»", conflict.Detail);

        await SetTagsAsync(org, "M365 = VIP");
        await ReconcileAsync(org);

        Assert.Equal(PlanTagTaskStatus.Done, (await TasksAsync(org)).Single(t => t.Id == conflict.Id).Status);
        Assert.Single(await EnrollmentsAsync(org), e => e.EndsAt == null);
    }

    [Fact]
    public async Task TagLevelDiffersFromConfirmedPlan_OnlyNotices_TheHubDoesNotChangeIt()
    {
        var org = await SeedOrgAsync("Azure = VIP");
        var plan = await PurchasedAsync(org, "MS-AZURE-BUSINESS");

        await ReconcileAsync(org);
        await ReconcileAsync(org);

        var e = Assert.Single(await EnrollmentsAsync(org));
        Assert.Equal((plan.Id, (DateTimeOffset?)null), (e.Id, e.EndsAt));
        Assert.Single(await TasksAsync(org), t => t.Kind == PlanTagTaskKind.PlanMismatch && t.Status == PlanTagTaskStatus.Open);
    }

    [Fact]
    public async Task PurchaseActivated_WritesTheTag_WithSimulatedWriter_ReplacingTheOtherLevel_KeepingOtherTags()
    {
        var org = await SeedOrgAsync("Cliente Oro", "M365 = Business", "Plan-VIP");
        var plan = await PurchasedAsync(org, "MS-M365-ENTERPRISE");
        var writer = new RecordingWriter(succeed: true);
        var service = Service(writer, new PartnerCenterWriteOptions { CustomerTags = true, Mode = PartnerCenterWriteMode.Live, TenantAllowlist = [_tenant.ToString()] });

        await _factory.WithDbAsync(async db =>
        {
            await service.OnPlanActivatedAsync(db, plan.SourceOrderLineId!.Value, "test", CancellationToken.None);
            return 0;
        });

        var call = Assert.Single(writer.Calls);
        Assert.Equal(_tenant, call.Tenant);
        Assert.Equal(new[] { "Cliente Oro", "Plan-VIP", "M365 = Enterprise" }, call.Tags);
        var stored = await _factory.WithDbAsync(db => db.Organizations.SingleAsync(o => o.Id == org));
        Assert.Equal(call.Tags, PlanTagParser.Split(stored.PartnerCenterTags));
        Assert.NotNull((await EnrollmentsAsync(org)).Single().TagSeenAt);
        Assert.Empty(await TasksAsync(org));
        var log = Assert.Single(await LogAsync(org));
        Assert.Equal((ChangeAction.PlanTagAdded, ChangeResult.Sent, PlanTagService.WrittenCode, "M365 = Business", "M365 = Enterprise"),
            (log.Action, log.Result, log.ResultCode, log.StatusBefore, log.StatusAfter));
    }

    [Fact]
    public async Task PurchaseActivated_WithoutWrites_LeavesConsoleTask_ResolvedWhenTheSyncSeesTheTag()
    {
        var org = await SeedOrgAsync("M365 = Business");
        // The Business tag's plan was replaced in the Hub by an Enterprise purchase.
        var plan = await PurchasedAsync(org, "MS-M365-ENTERPRISE");
        var writer = new RecordingWriter(succeed: true);
        var service = Service(writer); // flag PartnerCenter:Writes:CustomerTags off (default)

        await _factory.WithDbAsync(async db =>
        {
            await service.OnPlanActivatedAsync(db, plan.SourceOrderLineId!.Value, "test", CancellationToken.None);
            return 0;
        });

        Assert.Empty(writer.Calls);
        var task = Assert.Single(await TasksAsync(org));
        Assert.Equal((PlanTagTaskKind.AssignTag, "M365 = Enterprise", "M365 = Business", PlanTagTaskStatus.Open), (task.Kind, task.Tag, task.ReplacesTag, task.Status));
        Assert.Contains("Asignar etiqueta «M365 = Enterprise» en Partner Center", task.Detail);
        Assert.Equal(PlanTagService.ManualTaskCode, Assert.Single(await LogAsync(org)).ResultCode);

        // While the task is open the sync leaves the technology alone (no mismatch, no new plan).
        await ReconcileAsync(org, service);
        Assert.Single(await TasksAsync(org));
        Assert.Single(await EnrollmentsAsync(org));

        // The operator assigned it in Partner Center: the next sync closes the task and links the tag to the plan.
        await SetTagsAsync(org, "M365 = Enterprise");
        await ReconcileAsync(org, service);
        Assert.Equal(PlanTagTaskStatus.Done, Assert.Single(await TasksAsync(org)).Status);
        Assert.NotNull(Assert.Single(await EnrollmentsAsync(org)).TagSeenAt);
    }

    [Fact]
    public async Task DefaultWriter_HasNoDocumentedApi_AndNeverWrites_EvenWithTheFlagOn()
    {
        var org = await SeedOrgAsync();
        var plan = await PurchasedAsync(org, "MS-AZURE-VIP");
        var service = Service(writes: new PartnerCenterWriteOptions { CustomerTags = true, Mode = PartnerCenterWriteMode.Live, TenantAllowlist = [_tenant.ToString()] });

        await _factory.WithDbAsync(async db =>
        {
            await service.OnPlanActivatedAsync(db, plan.SourceOrderLineId!.Value, "test", CancellationToken.None);
            return 0;
        });

        var task = Assert.Single(await TasksAsync(org));
        Assert.Equal((PlanTagTaskKind.AssignTag, "Azure = VIP"), (task.Kind, task.Tag));
        Assert.Contains("no documenta", task.Detail);
        Assert.All(_factory.PartnerCenter.Requests, r => Assert.Equal(HttpMethod.Get, r.Method));
    }

    // ---------- through the customer sync and the console ----------

    private async Task<SyncRunDto> RunCustomerSyncAsync()
    {
        var client = _factory.CreateClientAs(TestUser.Operator());
        var start = await client.PostAsync("/api/v1/partner-center/sync/customers", null);
        Assert.Equal(HttpStatusCode.Accepted, start.StatusCode);
        var run = (await start.Content.ReadFromJsonAsync<SyncRunDto>(Json))!;
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            run = (await client.GetFromJsonAsync<SyncRunDto>($"/api/v1/partner-center/sync/runs/{run.Id}", Json))!;
            if (run.Status is not (SyncStatus.Pending or SyncStatus.Running))
            {
                return run;
            }
            await Task.Delay(50);
        }
        throw new TimeoutException("Customer sync did not finish.");
    }

    [Fact]
    public async Task CustomerSync_ReadsTags_PerCustomerWhenTheListLacksThem_CreatesPlan_AndTheConsoleListsAndClosesTheNotice()
    {
        await SeedCatalogAsync();
        // The list carries no tags (as portal-soporte found): the sync reads the customer on its own.
        _factory.PartnerCenter.Customers.Add(FakePartnerCenter.Customer(_tenant, "Tailspin"));
        _factory.PartnerCenter.CustomerById[_tenant.ToString()] =
            FakePartnerCenter.Customer(_tenant, "Tailspin") with { Tags = ["Azure = Enterprise", "Plan-Business"] };

        var run = await RunCustomerSyncAsync();

        Assert.Equal(SyncStatus.Succeeded, run.Status);
        var org = await _factory.WithDbAsync(db => db.Organizations.SingleAsync(o => o.PartnerCenterTenantId == _tenant));
        Assert.Equal(new[] { "Azure = Enterprise", "Plan-Business" }, PlanTagParser.Split(org.PartnerCenterTags));
        var e = Assert.Single(await EnrollmentsAsync(org.Id));
        Assert.Equal((ManagedServiceLine.Azure, ManagedPlanEnrollmentOrigin.PartnerCenterTag), (e.ServiceLine, e.Origin));
        Assert.All(_factory.PartnerCenter.Requests, r => Assert.Equal(HttpMethod.Get, r.Method));

        var op = _factory.CreateClientAs(TestUser.Operator());
        var list = (await op.GetFromJsonAsync<PlanTagTaskListDto>("/api/v1/plan-tag-tasks", Json))!;
        var item = Assert.Single(list.Items, i => i.OrganizationId == org.Id);
        Assert.Equal((PlanTagTaskKind.EnrollmentCreated, 1, false), (item.Kind, list.OpenCount, list.WritesEnabled));
        Assert.Equal(HttpStatusCode.Forbidden,
            (await _factory.CreateClientAs(TestUser.Customer()).GetAsync("/api/v1/plan-tag-tasks")).StatusCode);

        var done = await op.PostAsJsonAsync($"/api/v1/plan-tag-tasks/{item.Id}/done", new CompletePlanTagTaskRequest(item.ConcurrencyStamp), Json);
        Assert.Equal(HttpStatusCode.OK, done.StatusCode);
        Assert.Equal(PlanTagTaskStatus.Done, (await done.Content.ReadFromJsonAsync<PlanTagTaskDto>(Json))!.Status);
        Assert.Equal(HttpStatusCode.Conflict,
            (await op.PostAsJsonAsync($"/api/v1/plan-tag-tasks/{item.Id}/done", new CompletePlanTagTaskRequest(item.ConcurrencyStamp), Json)).StatusCode);

        // A second sync with the same tags changes nothing.
        await RunCustomerSyncAsync();
        Assert.Single(await EnrollmentsAsync(org.Id));
        Assert.Equal(0, (await op.GetFromJsonAsync<PlanTagTaskListDto>("/api/v1/plan-tag-tasks", Json))!.OpenCount);
    }

    [Fact]
    public async Task PartnerEndsPlanInConsole_LeavesRemoveTagTask_AndTheSyncDoesNotRecreateIt()
    {
        var org = await SeedOrgAsync("M365 = Enterprise");
        await ReconcileAsync(org);
        var pending = Assert.Single(await EnrollmentsAsync(org));

        var op = _factory.CreateClientAs(TestUser.Operator());
        var end = await op.PostAsJsonAsync($"/api/v1/organizations/{org}/managed-plans/{pending.Id}/end",
            new EndManagedPlanRequest(pending.ConcurrencyStamp, null, "Cliente no renovó"), Json);
        Assert.Equal(HttpStatusCode.OK, end.StatusCode);

        var remove = Assert.Single(await TasksAsync(org), t => t.Kind == PlanTagTaskKind.RemoveTag);
        Assert.Equal(("M365 = Enterprise", PlanTagTaskStatus.Open), (remove.Tag, remove.Status));

        await ReconcileAsync(org);
        Assert.Single(await EnrollmentsAsync(org));

        await SetTagsAsync(org);
        await ReconcileAsync(org);
        Assert.Equal(PlanTagTaskStatus.Done, (await TasksAsync(org)).Single(t => t.Id == remove.Id).Status);
        Assert.Single(await EnrollmentsAsync(org));
    }
}
