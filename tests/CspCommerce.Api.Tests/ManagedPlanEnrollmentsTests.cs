using System.Net;
using System.Net.Http.Json;
using CspCommerce.Api.Billing;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Marketplace;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Provisioning;
using CspCommerce.Api.Security;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace CspCommerce.Api.Tests;

/// <summary>
/// MANAGED-02: managed-services plans as enrollments with a frozen rate, a start and an end. A plan the partner ends stops
/// being charged after its period and frees its line; editing the catalog never changes what was bought; plans delivered
/// before MANAGED-02 are not charged until confirmed; the database decides a race for the same line.
/// </summary>
public sealed class ManagedPlanEnrollmentsTests : IDisposable
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;
    private static readonly DateTimeOffset Now = new(2026, 10, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset October = new(2026, 10, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset November = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly Guid _tenant = Guid.NewGuid();
    private readonly TestUser _admin = TestUser.Customer();
    private readonly TestUser _operator = TestUser.Operator();
    private readonly TestUser _platformAdmin = TestUser.Admin();
    private readonly SettableTimeProvider _clock = new(Now);
    private ApiFactory _factory;

    public ManagedPlanEnrollmentsTests() => _factory = new ApiFactory { Clock = _clock };

    public void Dispose() => _factory.Dispose();

    private async Task<(Organization Org, Dictionary<string, Guid> Plans)> SeedAsync()
    {
        var org = await _factory.SeedOrganizationAsync("Fabrikam " + Guid.NewGuid(), (_admin.ObjectId, OrganizationRole.CustomerAdmin));
        var plans = await _factory.WithDbAsync(async db =>
        {
            (await db.Organizations.FindAsync(org.Id))!.PartnerCenterTenantId = _tenant;
            var category = new ProductCategory { Name = "Servicios administrados", Slug = "sa-" + Guid.NewGuid().ToString("N")[..8] };
            db.ProductCategories.Add(category);
            var items = ManagedServicePlans.Templates.Select(t => new CatalogItem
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
            }).ToList();
            db.CatalogItems.AddRange(items);
            await db.SaveChangesAsync();
            return items.ToDictionary(i => i.Sku, i => i.Id);
        });
        return (org, plans);
    }

    /// <summary>A plan delivered live with its enrollment, as provisioning (or the backfill) leaves it.</summary>
    private Task<ManagedPlanEnrollment> EnrollAsync(Guid orgId, Guid itemId, DateTimeOffset startsAt,
        ManagedPlanEnrollmentStatus status = ManagedPlanEnrollmentStatus.Active, ManagedPlanEnrollmentOrigin origin = ManagedPlanEnrollmentOrigin.Purchase) =>
        _factory.WithDbAsync(async db =>
        {
            var item = await db.CatalogItems.SingleAsync(i => i.Id == itemId);
            var line = new OrderLine { Kind = OrderLineKind.NewSubscription, CatalogItemId = itemId, Quantity = 1 };
            line.SnapshotItem(item);
            var order = new Order { OrganizationId = orgId, Number = $"ORD-{Guid.NewGuid():N}"[..20], Status = OrderStatus.Provisioned, Lines = [line] };
            db.Orders.Add(order);
            db.ProvisioningOperations.Add(new ProvisioningOperation
            {
                OrderId = order.Id,
                OrderLineId = line.Id,
                OrganizationId = orgId,
                Kind = OrderLineKind.NewSubscription,
                Mode = ProvisioningMode.Live,
                Status = ProvisioningStatus.Succeeded,
                CompletedAt = startsAt,
            });
            var enrollment = new ManagedPlanEnrollment
            {
                OrganizationId = orgId,
                ServiceLine = item.ServiceLine!.Value,
                CatalogItemId = itemId,
                PlanName = item.Name,
                Sku = item.Sku,
                PercentOfStatement = item.PercentOfStatement!.Value,
                PercentBase = item.EffectivePercentBase!.Value,
                Status = status,
                Origin = origin,
                StartsAt = startsAt,
                SourceOrderLineId = line.Id,
                SourceOrderId = order.Id,
            };
            db.ManagedPlanEnrollments.Add(enrollment);
            await db.SaveChangesAsync();
            return enrollment;
        });

    private async Task<OrderDto> NewOrderAsync(Guid orgId, TestUser? user = null)
    {
        var created = await _factory.CreateClientAs(user ?? _admin).PostAsync($"/api/v1/organizations/{orgId}/orders", null);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return (await created.Content.ReadFromJsonAsync<OrderDto>(Json))!;
    }

    private Task<HttpResponseMessage> AddAsync(Guid orgId, Guid orderId, Guid itemId, TestUser? user = null) =>
        _factory.CreateClientAs(user ?? _admin).PostAsJsonAsync($"/api/v1/organizations/{orgId}/orders/{orderId}/lines",
            new AddOrderLineRequest(itemId, 1, null, null), Json);

    private async Task<HttpResponseMessage> SubmitAsync(Guid orgId, Guid orderId, TestUser? user = null)
    {
        var client = _factory.CreateClientAs(user ?? _admin);
        var order = (await client.GetFromJsonAsync<OrderDto>($"/api/v1/organizations/{orgId}/orders/{orderId}", Json))!;
        return await client.PostAsJsonAsync($"/api/v1/organizations/{orgId}/orders/{orderId}/submit", new OrderActionRequest(order.ConcurrencyStamp, null), Json);
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<ProblemDetails>(Json))!.Extensions.TryGetValue("code", out var code) ? code?.ToString() : null;

    private async Task<TestUser> SecondMemberAsync(Guid orgId)
    {
        var user = TestUser.Customer();
        await _factory.WithDbAsync(async db =>
        {
            db.OrganizationMemberships.Add(new OrganizationMembership { OrganizationId = orgId, UserObjectId = user.ObjectId, Role = OrganizationRole.CustomerAdmin });
            return await db.SaveChangesAsync();
        });
        return user;
    }

    /// <summary>A Microsoft invoice of one month with license and Azure charges of that month, and the customer's draft statement.</summary>
    private async Task<CustomerStatement> StatementForAsync(Guid orgId, DateTimeOffset monthStart, decimal licenses = 100m, decimal azure = 200m)
    {
        var monthEnd = ManagedPlanEnrollments.EndOfMonth(monthStart);
        var invoiceId = await _factory.WithDbAsync(async db =>
        {
            var invoice = new PartnerInvoice
            {
                InvoiceNumber = "G" + Guid.NewGuid().ToString("N")[..9].ToUpperInvariant(),
                IngestStatus = InvoiceIngestStatus.Ingested,
                Currency = "USD",
                BillingPeriodStart = monthStart,
                BillingPeriodEnd = monthEnd,
            };
            db.PartnerInvoices.Add(invoice);
            await db.SaveChangesAsync();
            ReconciliationLine Line(string product, string name, decimal subtotal) => new()
            {
                PartnerInvoiceId = invoice.Id,
                CustomerTenantId = _tenant,
                OrganizationId = orgId,
                ProductId = product,
                SkuId = "0001",
                ProductName = name,
                ChargeType = "new",
                Subtotal = subtotal,
                Total = subtotal,
                Currency = "USD",
                ChargeStartDate = monthStart,
                ChargeEndDate = monthEnd,
            };
            db.ReconciliationLines.AddRange(Line("CFQ7TTC0LH18", "Microsoft 365 Business Basic", licenses), Line("DZH318Z0BPS6", "Azure plan", azure));
            await db.SaveChangesAsync();
            return invoice.Id;
        });
        return await RegenerateAsync(invoiceId, orgId);
    }

    private async Task<CustomerStatement> RegenerateAsync(Guid invoiceId, Guid orgId)
    {
        using var scope = _factory.Services.CreateScope();
        var billing = scope.ServiceProvider.GetRequiredService<BillingService>();
        await _factory.WithDbAsync(async db => (await billing.GenerateDraftStatementsAsync(db, invoiceId, CancellationToken.None)).Created);
        return await _factory.WithDbAsync(db => db.CustomerStatements.Include(s => s.Lines).SingleAsync(s => s.OrganizationId == orgId && s.PartnerInvoiceId == invoiceId));
    }

    private static List<decimal> ManagedFees(CustomerStatement statement) =>
        statement.Lines.Where(l => l.Category == StatementLineCategory.ManagedService && !l.IsDeleted).Select(l => l.RevenueUsd).Order().ToList();

    private async Task<ManagedPlanEnrollmentDto> EnrollmentDtoAsync(Guid orgId, Guid enrollmentId)
    {
        var list = await _factory.CreateClientAs(_operator).GetFromJsonAsync<ManagedPlanEnrollmentListDto>($"/api/v1/organizations/{orgId}/managed-plans", Json);
        return list!.Items.Single(e => e.Id == enrollmentId);
    }

    [Fact]
    public async Task EndedPlan_IsChargedUntilTheEndOfTheMonth_NotInTheNextPeriod_AndFreesTheLine()
    {
        var (org, plans) = await SeedAsync();
        var plan = await EnrollAsync(org.Id, plans["MS-M365-ENTERPRISE"], new DateTimeOffset(2026, 9, 10, 0, 0, 0, TimeSpan.Zero));
        var order = await NewOrderAsync(org.Id);
        var blocked = await AddAsync(org.Id, order.Id, plans["MS-M365-VIP"]);
        var dto = await EnrollmentDtoAsync(org.Id, plan.Id);

        var customerTries = await _factory.CreateClientAs(_admin).PostAsJsonAsync(
            $"/api/v1/organizations/{org.Id}/managed-plans/{plan.Id}/end", new EndManagedPlanRequest(dto.ConcurrencyStamp), Json);
        var stale = await _factory.CreateClientAs(_operator).PostAsJsonAsync(
            $"/api/v1/organizations/{org.Id}/managed-plans/{plan.Id}/end", new EndManagedPlanRequest(Guid.NewGuid()), Json);
        var ended = await _factory.CreateClientAs(_operator).PostAsJsonAsync(
            $"/api/v1/organizations/{org.Id}/managed-plans/{plan.Id}/end", new EndManagedPlanRequest(dto.ConcurrencyStamp, Reason: "Cambio a VIP"), Json);
        var endedDto = (await ended.Content.ReadFromJsonAsync<ManagedPlanEnrollmentDto>(Json))!;
        var again = await _factory.CreateClientAs(_operator).PostAsJsonAsync(
            $"/api/v1/organizations/{org.Id}/managed-plans/{plan.Id}/end", new EndManagedPlanRequest(endedDto.ConcurrencyStamp), Json);
        var freed = await AddAsync(org.Id, order.Id, plans["MS-M365-VIP"]);

        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Equal(ManagedServicePlans.LineTakenMicrosoft365Code, await CodeAsync(blocked));
        Assert.Equal(HttpStatusCode.Forbidden, customerTries.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(HttpStatusCode.OK, ended.StatusCode);
        // D1 (default): charged until the end of the current month; the line is free at once.
        Assert.Equal(new DateTimeOffset(2026, 10, 31, 23, 59, 59, TimeSpan.Zero), endedDto.EndsAt);
        Assert.Equal(ManagedPlanEnrollmentStatus.Active, endedDto.Status);
        Assert.Equal(_operator.ObjectId, endedDto.EndedBy);
        Assert.Equal("Cambio a VIP", endedDto.EndReason);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal(HttpStatusCode.OK, freed.StatusCode);
        // The end is in the audit log, like every change.
        Assert.True(await _factory.WithDbAsync(db => db.AuditEntries.AnyAsync(a => a.EntityType == nameof(ManagedPlanEnrollment) &&
            a.EntityId == plan.Id && a.Action == "Updated" && a.ActorObjectId == _operator.ObjectId)));

        // October (the period it was ended in) is still charged; November is not.
        Assert.Equal([15.00m], ManagedFees(await StatementForAsync(org.Id, October)));
        Assert.Empty(ManagedFees(await StatementForAsync(org.Id, November)));
    }

    [Fact]
    public async Task NewPlanAfterAnEnd_StartsInTheNextPeriod_SoEachPeriodChargesOnePlanOfTheLine()
    {
        var (org, plans) = await SeedAsync();
        var old = await EnrollAsync(org.Id, plans["MS-M365-BUSINESS"], new DateTimeOffset(2026, 8, 1, 0, 0, 0, TimeSpan.Zero));
        var dto = await EnrollmentDtoAsync(org.Id, old.Id);
        Assert.Equal(HttpStatusCode.OK, (await _factory.CreateClientAs(_operator).PostAsJsonAsync(
            $"/api/v1/organizations/{org.Id}/managed-plans/{old.Id}/end", new EndManagedPlanRequest(dto.ConcurrencyStamp), Json)).StatusCode);

        // D3 (default): the plan delivered now starts on November 1.
        var start = await _factory.WithDbAsync(db => ManagedPlanEnrollments.StartForNewPlanAsync(
            db, org.Id, ManagedServiceLine.Microsoft365, Guid.Empty, new ManagedServicesOptions(), Now, CancellationToken.None));
        Assert.Equal(November, start);
        var vip = await EnrollAsync(org.Id, plans["MS-M365-VIP"], start);

        Assert.Equal([10.00m], ManagedFees(await StatementForAsync(org.Id, October)));
        Assert.Equal([25.00m], ManagedFees(await StatementForAsync(org.Id, November)));
        Assert.NotEqual(old.Id, vip.Id);
        // D3 = SamePeriod: the new plan starts at delivery, and in the overlapping period only the newest is charged.
        var samePeriod = await _factory.WithDbAsync(db => ManagedPlanEnrollments.StartForNewPlanAsync(
            db, org.Id, ManagedServiceLine.Microsoft365, Guid.Empty, new ManagedServicesOptions { NewPlanStart = ManagedNewPlanStart.SamePeriod }, Now,
            CancellationToken.None));
        Assert.Equal(Now, samePeriod);
    }

    [Fact]
    public async Task EditingTheCatalogPercent_NeverChangesWhatAnEnrolledCustomerIsCharged()
    {
        var (org, plans) = await SeedAsync();
        await EnrollAsync(org.Id, plans["MS-AZURE-VIP"], new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero));
        await _factory.WithDbAsync(async db =>
        {
            (await db.CatalogItems.SingleAsync(i => i.Id == plans["MS-AZURE-VIP"])).PercentOfStatement = 40m;
            return await db.SaveChangesAsync();
        });

        // 25 % of 200 (the frozen rate), not 40 %.
        Assert.Equal([50.00m], ManagedFees(await StatementForAsync(org.Id, October)));
    }

    [Fact]
    public async Task PendingConfirmation_IsNotCharged_UntilThePartnerConfirms_ThenFromTheCurrentMonth()
    {
        var (org, plans) = await SeedAsync();
        var legacy = await EnrollAsync(org.Id, plans["MS-M365-VIP"], new DateTimeOffset(2026, 5, 1, 0, 0, 0, TimeSpan.Zero),
            ManagedPlanEnrollmentStatus.PendingConfirmation, ManagedPlanEnrollmentOrigin.Backfill);
        var september = await StatementForAsync(org.Id, new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero));
        var october = await StatementForAsync(org.Id, October);
        var order = await NewOrderAsync(org.Id);
        var blocked = await AddAsync(org.Id, order.Id, plans["MS-M365-BUSINESS"]);

        var dto = await EnrollmentDtoAsync(org.Id, legacy.Id);
        var confirmed = await _factory.CreateClientAs(_operator).PostAsJsonAsync(
            $"/api/v1/organizations/{org.Id}/managed-plans/{legacy.Id}/confirm", new ConfirmManagedPlanRequest(dto.ConcurrencyStamp), Json);
        var confirmedDto = (await confirmed.Content.ReadFromJsonAsync<ManagedPlanEnrollmentDto>(Json))!;
        var twice = await _factory.CreateClientAs(_operator).PostAsJsonAsync(
            $"/api/v1/organizations/{org.Id}/managed-plans/{legacy.Id}/confirm", new ConfirmManagedPlanRequest(confirmedDto.ConcurrencyStamp), Json);

        Assert.Empty(ManagedFees(september));
        Assert.Empty(ManagedFees(october));
        // Unconfirmed, it still holds the line (the customer has the plan).
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        Assert.Equal(ManagedPlanEnrollmentStatus.Active, confirmedDto.Status);
        Assert.Equal(October, confirmedDto.StartsAt);
        Assert.Equal(HttpStatusCode.Conflict, twice.StatusCode);
        // Confirmed: charged from the current month (regenerating October), never retroactively (September stays without it).
        Assert.Equal([25.00m], ManagedFees(await RegenerateAsync(october.PartnerInvoiceId, org.Id)));
        Assert.Empty(ManagedFees(await RegenerateAsync(september.PartnerInvoiceId, org.Id)));
    }

    [Fact]
    public async Task LegacyPurchasesOption_ChargeFrozenPercent_ChargesUnconfirmedBackfill_WithoutAnotherMigration()
    {
        _factory.Dispose();
        _factory = new ApiFactory { Clock = _clock, Settings = new() { ["ManagedServices:LegacyPurchases"] = "ChargeFrozenPercent" } };
        var (org, plans) = await SeedAsync();
        await EnrollAsync(org.Id, plans["MS-M365-ENTERPRISE"], new DateTimeOffset(2026, 5, 1, 0, 0, 0, TimeSpan.Zero),
            ManagedPlanEnrollmentStatus.PendingConfirmation, ManagedPlanEnrollmentOrigin.Backfill);
        // A reservation (an order in progress) is never charged, whatever the option.
        await EnrollAsync(org.Id, plans["MS-AZURE-VIP"], new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero), ManagedPlanEnrollmentStatus.Requested);

        Assert.Equal([15.00m], ManagedFees(await StatementForAsync(org.Id, October)));
    }

    [Fact]
    public async Task ProvisioningFailed_RejectedAndCancelledOrders_DoNotHoldTheLine()
    {
        var (org, plans) = await SeedAsync();
        var second = await SecondMemberAsync(org.Id);
        var third = await SecondMemberAsync(org.Id);
        var failed = await NewOrderAsync(org.Id);
        Assert.Equal(HttpStatusCode.OK, (await AddAsync(org.Id, failed.Id, plans["MS-AZURE-BUSINESS"])).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SubmitAsync(org.Id, failed.Id)).StatusCode);
        var reservation = await _factory.WithDbAsync(db => db.ManagedPlanEnrollments.SingleAsync(e => e.SourceOrderId == failed.Id));
        await _factory.WithDbAsync(async db =>
        {
            (await db.Orders.SingleAsync(o => o.Id == failed.Id)).Status = OrderStatus.ProvisioningFailed;
            return await db.SaveChangesAsync();
        });

        var retry = await NewOrderAsync(org.Id, second);
        var add = await AddAsync(org.Id, retry.Id, plans["MS-AZURE-ENTERPRISE"], second);
        var submit = await SubmitAsync(org.Id, retry.Id, second);
        var released = await _factory.WithDbAsync(db => db.ManagedPlanEnrollments.SingleAsync(e => e.Id == reservation.Id));
        // The partner rejects the second order: the line is free again for a third.
        var pending = (await _factory.CreateClientAs(_operator).GetFromJsonAsync<OrderDto>($"/api/v1/organizations/{org.Id}/orders/{retry.Id}", Json))!;
        var rejected = await _factory.CreateClientAs(_operator).PostAsJsonAsync($"/api/v1/organizations/{org.Id}/orders/{retry.Id}/reject",
            new OrderActionRequest(pending.ConcurrencyStamp, "Plan no aprobado por el partner"), Json);
        var last = await NewOrderAsync(org.Id, third);
        var addLast = await AddAsync(org.Id, last.Id, plans["MS-AZURE-VIP"], third);
        var submitLast = await SubmitAsync(org.Id, last.Id, third);

        Assert.Equal(ManagedPlanEnrollmentStatus.Requested, reservation.Status);
        Assert.Equal(HttpStatusCode.OK, add.StatusCode);
        Assert.Equal(HttpStatusCode.OK, submit.StatusCode);
        Assert.Equal(ManagedPlanEnrollmentStatus.Ended, released.Status);
        Assert.Contains("ProvisioningFailed", released.EndReason);
        Assert.True(rejected.StatusCode == HttpStatusCode.OK, await rejected.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, addLast.StatusCode);
        Assert.Equal(HttpStatusCode.OK, submitLast.StatusCode);
        var open = await _factory.WithDbAsync(db => db.ManagedPlanEnrollments.Where(e => e.OrganizationId == org.Id && e.EndsAt == null &&
            e.Status != ManagedPlanEnrollmentStatus.Ended).ToListAsync());
        Assert.Equal(last.Id, Assert.Single(open).SourceOrderId);
    }

    [Fact]
    public async Task TwoSubmissionsOfTheSameLineAtOnce_OnlyOneSucceeds_TheDatabaseIndexDecides()
    {
        var (org, plans) = await SeedAsync();
        var users = new[] { _admin, await SecondMemberAsync(org.Id), await SecondMemberAsync(org.Id) };
        var orders = new List<OrderDto>();
        foreach (var (user, sku) in users.Zip(["MS-M365-BUSINESS", "MS-M365-ENTERPRISE", "MS-M365-VIP"]))
        {
            var order = await NewOrderAsync(org.Id, user);
            Assert.Equal(HttpStatusCode.OK, (await AddAsync(org.Id, order.Id, plans[sku], user)).StatusCode);
            orders.Add(order);
        }

        var results = await Task.WhenAll(users.Zip(orders).Select(p => SubmitAsync(org.Id, p.Second.Id, p.First)));

        Assert.Single(results, r => r.StatusCode == HttpStatusCode.OK);
        foreach (var refused in results.Where(r => r.StatusCode != HttpStatusCode.OK))
        {
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            Assert.Equal(ManagedServicePlans.LineTakenMicrosoft365Code, await CodeAsync(refused));
        }
        Assert.Single(await _factory.WithDbAsync(db => db.ManagedPlanEnrollments.Where(e => e.OrganizationId == org.Id &&
            e.Status == ManagedPlanEnrollmentStatus.Requested).ToListAsync()));

        // Without the application's checks, the index alone refuses a second open plan of the line (SQLite and PostgreSQL).
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => EnrollAsync(org.Id, plans["MS-M365-VIP"], Now));
        Assert.True(ManagedPlanEnrollments.IsLineTakenViolation(ex));
        // ... but not a plan of the other line.
        await EnrollAsync(org.Id, plans["MS-AZURE-VIP"], Now);
    }

    [Fact]
    public async Task ChangedCatalogPercent_AtSubmission_Returns409_AndTheCartShowsTheNewRateToConfirm()
    {
        var (org, plans) = await SeedAsync();
        var order = await NewOrderAsync(org.Id);
        var added = (await (await AddAsync(org.Id, order.Id, plans["MS-AZURE-ENTERPRISE"])).Content.ReadFromJsonAsync<OrderDto>(Json))!;
        await _factory.WithDbAsync(async db =>
        {
            (await db.CatalogItems.SingleAsync(i => i.Id == plans["MS-AZURE-ENTERPRISE"])).PercentOfStatement = 18m;
            return await db.SaveChangesAsync();
        });

        var first = await SubmitAsync(org.Id, order.Id);
        var cart = (await _factory.CreateClientAs(_admin).GetFromJsonAsync<OrderDto>($"/api/v1/organizations/{org.Id}/orders/{order.Id}", Json))!;
        var confirmed = await SubmitAsync(org.Id, order.Id);
        var reservation = await _factory.WithDbAsync(db => db.ManagedPlanEnrollments.SingleAsync(e => e.SourceOrderId == order.Id));

        Assert.Equal(15m, Assert.Single(added.Lines).PercentOfStatement);
        Assert.Equal(HttpStatusCode.Conflict, first.StatusCode);
        Assert.Equal(ManagedPlanEnrollments.PriceChangedCode, await CodeAsync(first));
        Assert.Equal(OrderStatus.Draft, cart.Status);
        Assert.Equal(18m, Assert.Single(cart.Lines).PercentOfStatement);
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        Assert.Equal((ManagedPlanEnrollmentStatus.Requested, 18m), (reservation.Status, reservation.PercentOfStatement));
    }

    [Fact]
    public async Task LivePurchase_ActivatesTheEnrollment_WithTheRateOfTheOrderLine_DryRunDoesNot()
    {
        _factory.Dispose();
        _factory = new ApiFactory
        {
            Settings = new()
            {
                ["PartnerCenter:Writes:Mode"] = "Live",
                ["PartnerCenter:Writes:TenantAllowlist:0"] = _tenant.ToString(),
                ["PartnerCenter:Writes:PartnerOnRecordAttestationAccepted"] = "true",
            },
        };
        var (org, plans) = await SeedAsync();
        var order = await NewOrderAsync(org.Id);
        Assert.Equal(HttpStatusCode.OK, (await AddAsync(org.Id, order.Id, plans["MS-M365-ENTERPRISE"])).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SubmitAsync(org.Id, order.Id)).StatusCode);
        var pending = (await _factory.CreateClientAs(_operator).GetFromJsonAsync<OrderDto>($"/api/v1/organizations/{org.Id}/orders/{order.Id}", Json))!;
        Assert.Equal(HttpStatusCode.OK, (await _factory.CreateClientAs(_operator).PostAsJsonAsync(
            $"/api/v1/organizations/{org.Id}/orders/{order.Id}/partner-approval", new OrderActionRequest(pending.ConcurrencyStamp, null), Json)).StatusCode);
        // The catalog changes after the purchase was approved: the enrollment keeps the order line's rate.
        await _factory.WithDbAsync(async db =>
        {
            (await db.CatalogItems.SingleAsync(i => i.Id == plans["MS-M365-ENTERPRISE"])).PercentOfStatement = 30m;
            return await db.SaveChangesAsync();
        });

        var admin = _factory.CreateClientAs(_platformAdmin);
        Assert.Equal(HttpStatusCode.Accepted, (await admin.PostAsJsonAsync($"/api/v1/organizations/{org.Id}/orders/{order.Id}/provision",
            new ProvisionRequest(pending.Number, DryRun: true), Json)).StatusCode);
        var afterDryRun = await WaitForEnrollmentAsync(order.Id, e => true);
        Assert.Equal(ManagedPlanEnrollmentStatus.Requested, afterDryRun.Status);
        for (var i = 0; i < 100 && (await _factory.WithDbAsync(db => db.ProvisioningOperations.AnyAsync(p => p.OrderId == order.Id &&
                 (p.Status == ProvisioningStatus.Pending || p.Status == ProvisioningStatus.InProgress)))); i++)
        {
            await Task.Delay(50);
        }
        Assert.Equal(HttpStatusCode.Accepted, (await admin.PostAsJsonAsync($"/api/v1/organizations/{org.Id}/orders/{order.Id}/provision",
            new ProvisionRequest(pending.Number, DryRun: false), Json)).StatusCode);
        var active = await WaitForEnrollmentAsync(order.Id, e => e.Status == ManagedPlanEnrollmentStatus.Active);

        Assert.Equal(15m, active.PercentOfStatement);
        Assert.Equal(ManagedServiceLine.Microsoft365, active.PercentBase);
        Assert.Equal("Enterprise", active.PlanName);
        Assert.Null(active.EndsAt);
        Assert.Equal(ManagedPlanEnrollmentOrigin.Purchase, active.Origin);
        var month = ManagedPlanEnrollments.StartOfMonth(active.StartsAt);
        Assert.Equal([15.00m], ManagedFees(await StatementForAsync(org.Id, month)));
    }

    private async Task<ManagedPlanEnrollment> WaitForEnrollmentAsync(Guid orderId, Func<ManagedPlanEnrollment, bool> done)
    {
        for (var i = 0; i < 300; i++)
        {
            var e = await _factory.WithDbAsync(db => db.ManagedPlanEnrollments.AsNoTracking().FirstOrDefaultAsync(x => x.SourceOrderId == orderId));
            if (e is not null && done(e))
            {
                return e;
            }
            await Task.Delay(50);
        }
        throw new TimeoutException("The enrollment did not reach the expected state.");
    }

    [Fact]
    public async Task RowLevelSecurity_ACustomerOnlySeesTheEnrollmentsOfTheirOrganization()
    {
        if (!ApiFactory.UsesPostgres)
        {
            return;
        }
        var (orgA, plansA) = await SeedAsync();
        var orgB = await _factory.SeedOrganizationAsync("Other " + Guid.NewGuid(), (Guid.NewGuid(), OrganizationRole.CustomerAdmin));
        await EnrollAsync(orgA.Id, plansA["MS-M365-VIP"], Now);
        await EnrollAsync(orgB.Id, plansA["MS-AZURE-VIP"], Now);

        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(_factory.ApplicationConnectionString).Options,
            new RlsCaller(_admin.ObjectId, Guid.Parse(TestUser.HomeTenantId)), TimeProvider.System);
        // Raw SQL and IgnoreQueryFilters bypass the EF filters on purpose: only RLS stands between the tenants.
        var raw = await db.Database.SqlQueryRaw<Guid>("SELECT \"OrganizationId\" AS \"Value\" FROM managed_plan_enrollments")
            .Where(id => id == orgA.Id || id == orgB.Id).ToListAsync();
        var touched = await db.ManagedPlanEnrollments.IgnoreQueryFilters().Where(e => e.OrganizationId == orgB.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.EndReason, "rls-probe"));

        Assert.Equal([orgA.Id], raw);
        Assert.Equal(0, touched);
    }

    private sealed record RlsCaller(Guid? ObjectId, Guid? TenantId) : ICurrentUser
    {
        public bool IsPartnerStaff => false;
        public bool IsHomeTenant => true;
        public string? CorrelationId => null;
    }
}

/// <summary>
/// MANAGED-02 migration on PostgreSQL (the only provider that runs migrations): plans delivered before it are backfilled as
/// PendingConfirmation with their rate frozen, once, and Down/Up is clean. Returns early on SQLite, like the other migration tests.
/// </summary>
public sealed class ManagedEnrollmentsMigrationTests
{
    private const string Before = "20261113202256_ManagedPlansPercent01";

    [Fact]
    public async Task Backfill_EnrollsDeliveredPlansOnce_PendingConfirmation_WithTheRateFrozen()
    {
        var server = Environment.GetEnvironmentVariable("CSPCH_TEST_POSTGRES");
        if (server is null)
        {
            return;
        }
        var connection = new Npgsql.NpgsqlConnectionStringBuilder(server) { Database = $"cspch_mig_{Guid.NewGuid():N}" }.ToString();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connection).Options;
        await using var db = new AppDbContext(options, new SystemActor(), TimeProvider.System);
        try
        {
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync(Before);
            Guid category = Guid.NewGuid(), org = Guid.NewGuid(), item = Guid.NewGuid();
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO product_categories ("Id","Name","Slug","SortOrder","Group","ConcurrencyStamp","CreatedAt","IsDeleted")
                VALUES ({category}, 'SA', 'sa', 0, 'Plan', gen_random_uuid(), now(), FALSE);
                INSERT INTO catalog_items ("Id","Sku","Name","CategoryId","Kind","BillingCycle","CostUsd","DefaultMarginPercent","MinQuantity","MaxQuantity",
                  "IsPublished","PublishToAllCustomers","Highlights","IsFeatured","IsQuoteOnly","PricingModel","ServiceLine","PercentOfStatement",
                  "ConcurrencyStamp","CreatedAt","IsDeleted")
                VALUES ({item}, 'MS-M365-ENTERPRISE', 'Enterprise', {category}, 'ManagedService', 'monthly', 0, 0, 1, 1, TRUE, TRUE, '[]', FALSE, FALSE,
                  'PercentOfStatement', 'Microsoft365', 15, gen_random_uuid(), now(), FALSE);
                INSERT INTO organizations ("Id","Name","CountryCode","Status","ConcurrencyStamp","CreatedAt","IsDeleted")
                VALUES ({org}, 'Contoso', 'GT', 'Active', gen_random_uuid(), now(), FALSE);
                """);
            async Task<Guid> DeliverAsync(string mode, string status)
            {
                Guid order = Guid.NewGuid(), line = Guid.NewGuid();
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO orders ("Id","OrganizationId","Number","Status","TotalUsd","SelfServiceApproved","ConcurrencyStamp","CreatedAt","IsDeleted")
                    VALUES ({order}, {org}, {"ORD-" + order.ToString("N")[..12]}, 'Provisioned', 0, FALSE, gen_random_uuid(), now(), FALSE);
                    INSERT INTO order_lines ("Id","OrderId","Kind","CatalogItemId","Quantity","UnitPriceUsd","LineTotalUsd","ItemName","Sku","ConcurrencyStamp","CreatedAt","IsDeleted")
                    VALUES ({line}, {order}, 'NewSubscription', {item}, 1, 0, 0, 'Enterprise', 'MS-M365-ENTERPRISE', gen_random_uuid(), now(), FALSE);
                    INSERT INTO provisioning_operations ("Id","OrderId","OrderLineId","OrganizationId","Kind","Mode","Status","RequestId","Attempts","CompletedAt",
                      "ConcurrencyStamp","CreatedAt","IsDeleted","Trigger","SourceChecks","RequestedBy")
                    VALUES (gen_random_uuid(), {order}, {line}, {org}, 'NewSubscription', {mode}, {status}, gen_random_uuid(), 1, now(), gen_random_uuid(), now(),
                      FALSE, 'Manual', 0, gen_random_uuid());
                    """);
                return line;
            }
            var delivered = await DeliverAsync("Live", "Succeeded");
            await DeliverAsync("DryRun", "DryRunCompleted");

            await migrator.MigrateAsync();
            // The backfill again (as an idempotent script would) adds nothing.
            await db.Database.ExecuteSqlRawAsync(CspCommerce.Api.Persistence.Migrations.ManagedEnrollments01.BackfillSql);
            var once = await db.ManagedPlanEnrollments.AsNoTracking().ToListAsync();
            // The catalog changes later: the frozen rate does not.
            await db.Database.ExecuteSqlAsync($"""UPDATE catalog_items SET "PercentOfStatement" = 40 WHERE "Id" = {item}""");
            await migrator.MigrateAsync(Before);
            await migrator.MigrateAsync();
            var again = await db.ManagedPlanEnrollments.AsNoTracking().ToListAsync();

            var e = Assert.Single(once);
            Assert.Equal((ManagedPlanEnrollmentStatus.PendingConfirmation, ManagedPlanEnrollmentOrigin.Backfill, 15m, ManagedServiceLine.Microsoft365, delivered),
                (e.Status, e.Origin, e.PercentOfStatement, e.PercentBase, e.SourceOrderLineId!.Value));
            // Down drops the table; Up backfills again from the order lines (now at the catalog's 40 % for a line without snapshot).
            Assert.Equal(delivered, Assert.Single(again).SourceOrderLineId);
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }

    /// <summary>
    /// H1: the backfill reads provisioning_operations, which has Row-Level Security. Run by a role that does not own the
    /// tables (a migration identity other than the owner, or the script by hand), the statement without the system setting
    /// sees no deliveries and inserts 0 rows silently; with it (the migration's BackfillSql) it enrolls the delivered plan.
    /// </summary>
    [Fact]
    public async Task H1_Backfill_AsARoleThatDoesNotOwnTheTables_StillEnrollsTheDeliveredPlans()
    {
        var server = Environment.GetEnvironmentVariable("CSPCH_TEST_POSTGRES");
        if (server is null)
        {
            return;
        }
        var connection = new Npgsql.NpgsqlConnectionStringBuilder(server) { Database = $"cspch_mig_{Guid.NewGuid():N}" }.ToString();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connection).Options;
        await using var db = new AppDbContext(options, new SystemActor(), TimeProvider.System);
        var role = $"cspch_nonowner_{Guid.NewGuid():N}"[..30];
        const string password = "ci-only-nonowner-password";
        try
        {
            await db.GetService<IMigrator>().MigrateAsync();
            Guid category = Guid.NewGuid(), org = Guid.NewGuid(), item = Guid.NewGuid(), order = Guid.NewGuid(), line = Guid.NewGuid();
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO product_categories ("Id","Name","Slug","SortOrder","Group","ConcurrencyStamp","CreatedAt","IsDeleted")
                VALUES ({category}, 'SA', 'sa', 0, 'Plan', gen_random_uuid(), now(), FALSE);
                INSERT INTO catalog_items ("Id","Sku","Name","CategoryId","Kind","BillingCycle","CostUsd","DefaultMarginPercent","MinQuantity","MaxQuantity",
                  "IsPublished","PublishToAllCustomers","Highlights","IsFeatured","IsQuoteOnly","PricingModel","ServiceLine","PercentOfStatement",
                  "ConcurrencyStamp","CreatedAt","IsDeleted")
                VALUES ({item}, 'MS-M365-ENTERPRISE', 'Enterprise', {category}, 'ManagedService', 'monthly', 0, 0, 1, 1, TRUE, TRUE, '[]', FALSE, FALSE,
                  'PercentOfStatement', 'Microsoft365', 15, gen_random_uuid(), now(), FALSE);
                INSERT INTO organizations ("Id","Name","CountryCode","Status","ConcurrencyStamp","CreatedAt","IsDeleted")
                VALUES ({org}, 'Contoso', 'GT', 'Active', gen_random_uuid(), now(), FALSE);
                INSERT INTO orders ("Id","OrganizationId","Number","Status","TotalUsd","SelfServiceApproved","ConcurrencyStamp","CreatedAt","IsDeleted")
                VALUES ({order}, {org}, {"ORD-" + order.ToString("N")[..12]}, 'Provisioned', 0, FALSE, gen_random_uuid(), now(), FALSE);
                INSERT INTO order_lines ("Id","OrderId","Kind","CatalogItemId","Quantity","UnitPriceUsd","LineTotalUsd","ItemName","Sku","ConcurrencyStamp","CreatedAt","IsDeleted")
                VALUES ({line}, {order}, 'NewSubscription', {item}, 1, 0, 0, 'Enterprise', 'MS-M365-ENTERPRISE', gen_random_uuid(), now(), FALSE);
                INSERT INTO provisioning_operations ("Id","OrderId","OrderLineId","OrganizationId","Kind","Mode","Status","RequestId","Attempts","CompletedAt",
                  "ConcurrencyStamp","CreatedAt","IsDeleted","Trigger","SourceChecks","RequestedBy")
                VALUES (gen_random_uuid(), {order}, {line}, {org}, 'NewSubscription', 'Live', 'Succeeded', gen_random_uuid(), 1, now(), gen_random_uuid(), now(),
                  FALSE, 'Manual', 0, gen_random_uuid());
                """);
            // Role names cannot be parameters; this one is a fixed prefix and a GUID.
#pragma warning disable EF1002
            await db.Database.ExecuteSqlRawAsync($"""
                CREATE ROLE {role} LOGIN PASSWORD '{password}';
                GRANT USAGE ON SCHEMA public TO {role};
                GRANT SELECT ON provisioning_operations, order_lines, catalog_items TO {role};
                GRANT SELECT, INSERT ON managed_plan_enrollments TO {role};
                """);
#pragma warning restore EF1002
            var asRole = new Npgsql.NpgsqlConnectionStringBuilder(connection) { Username = role, Password = password, Pooling = false }.ToString();
            async Task<int> RunAsync(string sql)
            {
                await using var c = new Npgsql.NpgsqlConnection(asRole);
                await c.OpenAsync();
                await using var command = new Npgsql.NpgsqlCommand(sql, c);
                return await command.ExecuteNonQueryAsync();
            }
            var setting = "SELECT set_config('app.is_system', 'on', true);";
            Assert.StartsWith(setting, CspCommerce.Api.Persistence.Migrations.ManagedEnrollments01.BackfillSql.TrimStart(), StringComparison.Ordinal);
            var withoutSetting = CspCommerce.Api.Persistence.Migrations.ManagedEnrollments01.BackfillSql.TrimStart()[setting.Length..];

            // Before the fix: RLS hides the deliveries from a non-owner, 0 rows, no error.
            await RunAsync(withoutSetting);
            Assert.Empty(await db.ManagedPlanEnrollments.AsNoTracking().ToListAsync());

            // The migration's statement: the delivered plan is enrolled, pending confirmation, at its frozen rate; and only once.
            await RunAsync(CspCommerce.Api.Persistence.Migrations.ManagedEnrollments01.BackfillSql);
            await RunAsync(CspCommerce.Api.Persistence.Migrations.ManagedEnrollments01.BackfillSql);
            var e = Assert.Single(await db.ManagedPlanEnrollments.AsNoTracking().ToListAsync());
            Assert.Equal((ManagedPlanEnrollmentStatus.PendingConfirmation, ManagedPlanEnrollmentOrigin.Backfill, 15m, line),
                (e.Status, e.Origin, e.PercentOfStatement, e.SourceOrderLineId!.Value));

            // The setting is local to that batch: a later statement on the same session is subject to RLS again.
            await using var session = new Npgsql.NpgsqlConnection(asRole);
            await session.OpenAsync();
            await using (var backfill = new Npgsql.NpgsqlCommand(CspCommerce.Api.Persistence.Migrations.ManagedEnrollments01.BackfillSql, session))
            {
                await backfill.ExecuteNonQueryAsync();
            }
            await using var count = new Npgsql.NpgsqlCommand("SELECT count(*) FROM provisioning_operations", session);
            Assert.Equal(0L, (long)(await count.ExecuteScalarAsync())!);
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
#pragma warning disable EF1002
            await using var cleanup = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(new Npgsql.NpgsqlConnectionStringBuilder(server) { Database = "postgres" }.ToString()).Options, new SystemActor(), TimeProvider.System);
            await cleanup.Database.ExecuteSqlRawAsync($"DROP ROLE IF EXISTS {role}");
#pragma warning restore EF1002
        }
    }
}
