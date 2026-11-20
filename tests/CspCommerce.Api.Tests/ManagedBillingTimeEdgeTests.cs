using System.Net;
using System.Net.Http.Json;
using CspCommerce.Api.Billing;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Marketplace;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace CspCommerce.Api.Tests;

/// <summary>
/// MANAGED-02 verification: the time edges of the managed-services fee with a <see cref="FakeTimeProvider"/>
/// (Microsoft.Extensions.TimeProvider.Testing), through the real endpoints and <see cref="BillingService"/>. Each test pins the
/// CURRENT behaviour; whether it is right, and the decisions it depends on, are in
/// docs/integrations/MANAGED-BILLING-INVARIANTS.md ("Bordes de tiempo"). Partner Center writes charge dates as UTC days.
/// The data model has no customer time zone: the months are UTC months (finding H5).
/// </summary>
public sealed class ManagedBillingTimeEdgeTests : IDisposable
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;
    private static readonly TimeSpan Guatemala = TimeSpan.FromHours(-6); // America/Guatemala, no daylight saving time

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 10, 20, 15, 0, 0, TimeSpan.Zero));
    private readonly TestUser _operator = TestUser.Operator();
    private readonly Guid _tenant = Guid.NewGuid();
    private ApiFactory _factory;

    public ManagedBillingTimeEdgeTests() => _factory = new ApiFactory { Clock = _clock };

    public void Dispose() => _factory.Dispose();

    private static DateTimeOffset Utc(int year, int month, int day, int hour = 0, int minute = 0, int second = 0) =>
        new(year, month, day, hour, minute, second, TimeSpan.Zero);

    private static DateTimeOffset Day(int year, int month, int day) => Utc(year, month, day);

    /// <summary>
    /// A Guatemala wall-clock instant as the clock gives it: <see cref="TimeProvider.GetUtcNow"/> is always UTC (offset 0), and
    /// <see cref="FakeTimeProvider"/> keeps whatever offset it is set with, which Npgsql refuses for timestamptz (API-PG-01).
    /// </summary>
    private static DateTimeOffset InGuatemala(DateTimeOffset local) => local.ToUniversalTime();

    private sealed record MsCharge(bool Azure, decimal Amount, DateTimeOffset Start, DateTimeOffset End);

    private async Task<(Guid Org, Guid Business, Guid Vip)> SeedAsync()
    {
        return await _factory.WithDbAsync(async db =>
        {
            var org = new Organization { Name = "Contoso GT " + Guid.NewGuid(), CountryCode = "GT", PartnerCenterTenantId = _tenant };
            db.Organizations.Add(org);
            var category = new ProductCategory { Name = "Servicios administrados", Slug = "sa-" + Guid.NewGuid().ToString("N")[..8] };
            CatalogItem Item(string sku, decimal percent) => new()
            {
                Sku = sku,
                Name = sku,
                Category = category,
                Kind = CatalogItemKind.ManagedService,
                BillingCycle = "monthly",
                MinQuantity = 1,
                MaxQuantity = 1,
                IsPublished = true,
                PricingModel = CatalogPricingModel.PercentOfStatement,
                ServiceLine = ManagedServiceLine.Microsoft365,
                PercentOfStatement = percent,
            };
            var business = Item("MS-M365-BUSINESS", 10m);
            var vip = Item("MS-M365-VIP", 25m);
            db.CatalogItems.AddRange(business, vip);
            await db.SaveChangesAsync();
            return (org.Id, business.Id, vip.Id);
        });
    }

    private Task<ManagedPlanEnrollment> EnrollAsync(Guid org, Guid item, decimal percent, DateTimeOffset startsAt, DateTimeOffset? endsAt = null,
        ManagedPlanEnrollmentStatus status = ManagedPlanEnrollmentStatus.Active, ManagedServiceLine line = ManagedServiceLine.Microsoft365) =>
        _factory.WithDbAsync(async db =>
        {
            var e = new ManagedPlanEnrollment
            {
                OrganizationId = org,
                ServiceLine = line,
                CatalogItemId = item,
                PlanName = percent + "%",
                PercentOfStatement = percent,
                PercentBase = line,
                Status = status,
                Origin = status == ManagedPlanEnrollmentStatus.PendingConfirmation ? ManagedPlanEnrollmentOrigin.Backfill : ManagedPlanEnrollmentOrigin.Purchase,
                StartsAt = startsAt,
                EndsAt = endsAt,
            };
            db.ManagedPlanEnrollments.Add(e);
            await db.SaveChangesAsync();
            return e;
        });

    /// <summary>A Microsoft invoice with these charges (its period spans them, as the ingestion leaves it), and the managed fees of its statement.</summary>
    private async Task<List<decimal>> FeesAsync(Guid org, params MsCharge[] charges) => await GenerateFeesAsync(await InvoiceAsync(org, charges));

    /// <summary>A Microsoft invoice with these charges, ingested (its period spans them, as the ingestion leaves it).</summary>
    private async Task<Guid> InvoiceAsync(Guid org, params MsCharge[] charges)
    {
        return await _factory.WithDbAsync(async db =>
        {
            var invoice = new PartnerInvoice
            {
                InvoiceNumber = "G" + Guid.NewGuid().ToString("N")[..9].ToUpperInvariant(),
                IngestStatus = InvoiceIngestStatus.Ingested,
                Currency = "USD",
                BillingPeriodStart = charges.Min(c => c.Start),
                BillingPeriodEnd = charges.Max(c => c.End),
            };
            db.PartnerInvoices.Add(invoice);
            db.ReconciliationLines.AddRange(charges.Select(c => new ReconciliationLine
            {
                PartnerInvoiceId = invoice.Id,
                CustomerTenantId = _tenant,
                OrganizationId = org,
                ProductId = c.Azure ? BillingCategories.AzurePlanProductId : "CFQ7TTC0LH18",
                SkuId = "0001",
                ProductName = c.Azure ? "Azure plan" : "Microsoft 365 E3",
                ChargeType = c.Amount < 0 ? "cancel" : "new",
                Subtotal = c.Amount,
                Total = c.Amount,
                Currency = "USD",
                ChargeStartDate = c.Start,
                ChargeEndDate = c.End,
            }));
            await db.SaveChangesAsync();
            return invoice.Id;
        });
    }

    /// <summary>Generates (or regenerates) the draft statements of the invoice and returns the managed fees of its statement.</summary>
    private async Task<List<decimal>> GenerateFeesAsync(Guid invoiceId)
    {
        using var scope = _factory.Services.CreateScope();
        var billing = scope.ServiceProvider.GetRequiredService<BillingService>();
        await _factory.WithDbAsync(db => billing.GenerateDraftStatementsAsync(db, invoiceId, CancellationToken.None));
        var statement = await _factory.WithDbAsync(db => db.CustomerStatements.Include(s => s.Lines).SingleAsync(s => s.PartnerInvoiceId == invoiceId));
        Assert.Equal(statement.Lines.Where(l => !l.IsDeleted).Sum(l => l.RevenueUsd), statement.RevenueUsd);
        return statement.Lines.Where(l => l.Category == StatementLineCategory.ManagedService).Select(l => l.RevenueUsd).Order().ToList();
    }

    private async Task<ManagedPlanEnrollmentDto> PostAsync(Guid org, Guid id, string action, object body)
    {
        var response = await _factory.CreateClientAs(_operator).PostAsJsonAsync($"/api/v1/organizations/{org}/managed-plans/{id}/{action}", body, Json);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ManagedPlanEnrollmentDto>(Json))!;
    }

    private async Task<Guid> StampAsync(Guid id) =>
        await _factory.WithDbAsync(db => db.ManagedPlanEnrollments.AsNoTracking().Where(e => e.Id == id).Select(e => e.ConcurrencyStamp).SingleAsync());

    // ------------------------------------------------------------------------------------------------ UTC vs Guatemala

    /// <summary>
    /// A charge of the 1st between 00:00 and 06:00 UTC is still the last day of the previous month in Guatemala (UTC-6). The
    /// engine uses UTC months: a plan ended at the end of October (UTC) is not charged on it. Microsoft bills in UTC days, so
    /// this matches the invoice; there is no customer zone that could make it otherwise (H5).
    /// </summary>
    [Fact]
    public async Task ChargeOnThe1stBetween0And6Utc_BelongsToTheUtcMonth_NotToGuatemalasLocalMonth()
    {
        var (org, business, _) = await SeedAsync();
        await EnrollAsync(org, business, 10m, Utc(2026, 9, 1), ManagedPlanEnrollments.EndOfMonth(Utc(2026, 10, 1)));
        var at = Utc(2026, 11, 1, 3, 30);
        Assert.Equal(10, at.ToOffset(Guatemala).Month); // 31 Oct 21:30 in Guatemala

        Assert.Empty(await FeesAsync(org, new MsCharge(false, 100m, at, at)));
        Assert.Equal([10.00m], await FeesAsync(org, new MsCharge(false, 100m, at.AddHours(-4), at.AddHours(-4)))); // 31 Oct 23:30 UTC
    }

    /// <summary>
    /// "Finalizar plan" (D1 EndOfCurrentMonth) pressed on 31 Oct at 19:00 in Guatemala is already 1 Nov 01:00 UTC: the plan
    /// ends on 30 Nov and November is charged in full. Current behaviour pinned; it is finding H6 (the UI shows the date, so the
    /// partner can see it, but the "current month" is the UTC one).
    /// </summary>
    [Fact]
    public async Task EndingOnTheLastEveningOfTheMonthInGuatemala_EndsAtTheEndOfTheNextUtcMonth()
    {
        var (org, business, _) = await SeedAsync();
        var plan = await EnrollAsync(org, business, 10m, Utc(2026, 9, 1));
        _clock.SetUtcNow(InGuatemala(new DateTimeOffset(2026, 10, 31, 19, 0, 0, Guatemala)));

        var ended = await PostAsync(org, plan.Id, "end", new EndManagedPlanRequest(await StampAsync(plan.Id)));

        Assert.Equal(Utc(2026, 11, 30, 23, 59, 59), ended.EndsAt);
        Assert.Equal([10.00m], await FeesAsync(org, new MsCharge(false, 100m, Day(2026, 11, 1), Day(2026, 11, 30))));
    }

    /// <summary>"Confirmar" (D2) at 20:00 on 31 Oct in Guatemala is 1 Nov UTC: charged from November; October never (not retroactive).</summary>
    [Fact]
    public async Task ConfirmingOnTheLastEveningOfTheMonthInGuatemala_StartsInTheNextUtcMonth_NeverRetroactively()
    {
        var (org, business, _) = await SeedAsync();
        var plan = await EnrollAsync(org, business, 10m, Utc(2025, 3, 1), status: ManagedPlanEnrollmentStatus.PendingConfirmation);
        Assert.Empty(await FeesAsync(org, new MsCharge(false, 100m, Day(2026, 10, 1), Day(2026, 10, 31))));
        _clock.SetUtcNow(InGuatemala(new DateTimeOffset(2026, 10, 31, 20, 0, 0, Guatemala)));

        var confirmed = await PostAsync(org, plan.Id, "confirm", new ConfirmManagedPlanRequest(await StampAsync(plan.Id)));

        Assert.Equal(Utc(2026, 11, 1), confirmed.StartsAt);
        Assert.Empty(await FeesAsync(org, new MsCharge(false, 100m, Day(2026, 10, 1), Day(2026, 10, 31))));
        Assert.Equal([10.00m], await FeesAsync(org, new MsCharge(false, 100m, Day(2026, 11, 1), Day(2026, 11, 30))));
    }

    // ------------------------------------------------------------------------------------------------ NCE annual, Azure in arrears

    /// <summary>
    /// NCE annual upfront charges cross months: the whole charge counts for the plan in force when it overlaps (no
    /// proration), so a plan ended on 31 Oct is charged on an annual term that started on 15 Oct, and not on one that starts on
    /// 15 Nov.
    /// </summary>
    [Fact]
    public async Task NceAnnualChargesCrossingMonths_CountWholeForThePlanTheyOverlap()
    {
        var (org, business, _) = await SeedAsync();
        await EnrollAsync(org, business, 10m, Utc(2026, 1, 1), ManagedPlanEnrollments.EndOfMonth(Utc(2026, 10, 1)));

        Assert.Equal([120.00m], await FeesAsync(org, new MsCharge(false, 1200m, Day(2026, 10, 15), Day(2027, 10, 14))));
        Assert.Empty(await FeesAsync(org, new MsCharge(false, 1200m, Day(2026, 11, 15), Day(2027, 11, 14))));
    }

    /// <summary>
    /// D3 NextPeriod with an NCE annual charge billed in the old plan's last month that overlaps the new plan: today the plan
    /// that started LAST takes it, so the October statement carries the new plan's 25 % (finding H4, a decision).
    /// </summary>
    [Fact]
    public async Task NceAnnualChargeBilledInTheOldPlansLastMonth_IsTakenByTheNextPeriodsPlan()
    {
        var (org, business, vip) = await SeedAsync();
        var old = await EnrollAsync(org, business, 10m, Utc(2026, 1, 1), ManagedPlanEnrollments.EndOfMonth(Utc(2026, 10, 1)));
        var start = await _factory.WithDbAsync(db => ManagedPlanEnrollments.StartForNewPlanAsync(db, org, ManagedServiceLine.Microsoft365, Guid.Empty,
            new ManagedServicesOptions(), _clock.GetUtcNow(), CancellationToken.None));
        Assert.Equal(Utc(2026, 11, 1), start);
        await EnrollAsync(org, vip, 25m, start);

        // October invoice: a monthly charge of October (old plan) and an annual term from 15 Oct (overlaps both plans).
        Assert.Equal([10.00m, 300.00m],
            await FeesAsync(org, new MsCharge(false, 100m, Day(2026, 10, 1), Day(2026, 10, 31)), new MsCharge(false, 1200m, Day(2026, 10, 15), Day(2027, 10, 14))));
        Assert.NotEqual(Guid.Empty, old.Id);
    }

    /// <summary>
    /// Azure is billed in arrears: October's consumption arrives on November's invoice. It is charged by the plan in force in
    /// October (even if it ended on 31 Oct) and not by a plan that started on 1 Nov.
    /// </summary>
    [Fact]
    public async Task AzureBilledInArrears_IsChargedByThePlanOfTheConsumptionMonth()
    {
        var (org, _, _) = await SeedAsync();
        var azureItems = await _factory.WithDbAsync(async db =>
        {
            var category = await db.ProductCategories.FirstAsync();
            CatalogItem Item(string sku, decimal percent) => new()
            {
                Sku = sku,
                Name = sku,
                Category = category,
                Kind = CatalogItemKind.ManagedService,
                BillingCycle = "monthly",
                MinQuantity = 1,
                MaxQuantity = 1,
                IsPublished = true,
                PricingModel = CatalogPricingModel.PercentOfStatement,
                ServiceLine = ManagedServiceLine.Azure,
                PercentOfStatement = percent,
            };
            var a = Item("MS-AZURE-BUSINESS", 10m);
            var b = Item("MS-AZURE-VIP", 25m);
            db.CatalogItems.AddRange(a, b);
            await db.SaveChangesAsync();
            return (a.Id, b.Id);
        });
        await EnrollAsync(org, azureItems.Item1, 10m, Utc(2026, 1, 1), ManagedPlanEnrollments.EndOfMonth(Utc(2026, 10, 1)), line: ManagedServiceLine.Azure);
        await EnrollAsync(org, azureItems.Item2, 25m, Utc(2026, 11, 1), line: ManagedServiceLine.Azure);

        // November invoice: October's Azure consumption (arrears) and a November license (no Microsoft 365 plan: no fee).
        Assert.Equal([50.00m], await FeesAsync(org, new MsCharge(true, 500m, Day(2026, 10, 1), Day(2026, 10, 31)),
            new MsCharge(false, 100m, Day(2026, 11, 1), Day(2026, 11, 30))));
        // December invoice: November's consumption, charged by the new plan.
        Assert.Equal([125.00m], await FeesAsync(org, new MsCharge(true, 500m, Day(2026, 11, 1), Day(2026, 11, 30))));
    }

    // ------------------------------------------------------------------------------------------------ prorations, credits, mid-month

    /// <summary>
    /// Prorations: Microsoft's prorated charge (a seat added on 20 Oct) is the base as is; the plan itself is not prorated, so a
    /// plan delivered on 20 Oct is charged on the whole October charge (StartsAt documents "a whole period").
    /// </summary>
    [Fact]
    public async Task Prorations_TheProratedChargeIsTheBase_ThePlanIsNotProrated()
    {
        var (org, business, _) = await SeedAsync();
        await EnrollAsync(org, business, 15m, Utc(2026, 10, 20, 15));

        // 15 % of 36.67 = 5.5005 → 5.50; 15 % of 100 = 15.00 (whole month although the plan started on the 20th).
        Assert.Equal([5.50m], await FeesAsync(org, new MsCharge(false, 36.67m, Day(2026, 10, 20), Day(2026, 10, 31))));
        Assert.Equal([15.00m], await FeesAsync(org, new MsCharge(false, 100m, Day(2026, 10, 1), Day(2026, 10, 31))));
    }

    /// <summary>
    /// Credit notes (negative amounts) reduce the base of the plan they fall in; a statement whose base for a plan is zero or
    /// negative adds no managed line, so a refund of an already charged period does not credit the fee back (finding H7).
    /// </summary>
    [Fact]
    public async Task CreditNotes_ReduceTheBase_ButANegativeBaseGivesNoCreditOfTheFee()
    {
        var (org, business, _) = await SeedAsync();
        await EnrollAsync(org, business, 10m, Utc(2026, 1, 1), ManagedPlanEnrollments.EndOfMonth(Utc(2026, 10, 1)));

        Assert.Equal([7.00m], await FeesAsync(org, new MsCharge(false, 100m, Day(2026, 10, 1), Day(2026, 10, 31)),
            new MsCharge(false, -30m, Day(2026, 10, 1), Day(2026, 10, 31))));
        // November invoice refunds October entirely: no line (neither a fee nor a credit of the 10.00 already charged).
        Assert.Empty(await FeesAsync(org, new MsCharge(false, -100m, Day(2026, 10, 1), Day(2026, 10, 31))));
    }

    /// <summary>
    /// A plan ended mid-month (D1 ChosenDate, 15 Oct): October's monthly charge and October's Azure consumption are charged in
    /// full (they overlap its period, no proration); a charge that starts on 16 Oct (an NCE anniversary term) is not.
    /// </summary>
    [Fact]
    public async Task PlanEndedMidMonth_ChargesWhatStartedBeforeItsEnd_NotWhatStartsAfter()
    {
        _factory.Dispose();
        _factory = new ApiFactory { Clock = _clock, Settings = new() { ["ManagedServices:EndMode"] = "ChosenDate" } };
        var (org, business, _) = await SeedAsync();
        var plan = await EnrollAsync(org, business, 10m, Utc(2026, 1, 1));
        var ended = await PostAsync(org, plan.Id, "end", new EndManagedPlanRequest(await StampAsync(plan.Id), new DateOnly(2026, 10, 15)));
        Assert.Equal(Utc(2026, 10, 15, 23, 59, 59), ended.EndsAt);

        Assert.Equal([10.00m], await FeesAsync(org, new MsCharge(false, 100m, Day(2026, 10, 1), Day(2026, 10, 31))));
        Assert.Empty(await FeesAsync(org, new MsCharge(false, 100m, Day(2026, 10, 16), Day(2026, 11, 15))));
        Assert.Equal([10.00m], await FeesAsync(org, new MsCharge(false, 100m, Day(2026, 10, 15), Day(2026, 10, 15))));
    }

    // ------------------------------------------------------------------------------------------------ D3

    /// <summary>
    /// D3 with the old plan ended at the end of October and the new one delivered on 20 Oct: NextPeriod starts it on 1 Nov, so
    /// October charges the old 10 % and November the new 25 %; SamePeriod starts it on 20 Oct and October charges only the
    /// new 25 % (the old plan gets nothing for October).
    /// </summary>
    [Theory]
    [InlineData(ManagedNewPlanStart.NextPeriod, 10.00, 25.00)]
    [InlineData(ManagedNewPlanStart.SamePeriod, 25.00, 25.00)]
    public async Task D3_NextPeriodVersusSamePeriod(ManagedNewPlanStart mode, decimal october, decimal november)
    {
        var (org, business, vip) = await SeedAsync();
        await EnrollAsync(org, business, 10m, Utc(2026, 1, 1), ManagedPlanEnrollments.EndOfMonth(_clock.GetUtcNow()));
        var start = await _factory.WithDbAsync(db => ManagedPlanEnrollments.StartForNewPlanAsync(db, org, ManagedServiceLine.Microsoft365, Guid.Empty,
            new ManagedServicesOptions { NewPlanStart = mode }, _clock.GetUtcNow(), CancellationToken.None));
        Assert.Equal(mode == ManagedNewPlanStart.NextPeriod ? Utc(2026, 11, 1) : _clock.GetUtcNow(), start);
        await EnrollAsync(org, vip, 25m, start);

        Assert.Equal([october], await FeesAsync(org, new MsCharge(false, 100m, Day(2026, 10, 1), Day(2026, 10, 31))));
        Assert.Equal([november], await FeesAsync(org, new MsCharge(false, 100m, Day(2026, 11, 1), Day(2026, 11, 30))));
    }

    // ------------------------------------------------------------------------------------------------ reported findings H2-H4
    // Findings another agent reported on MANAGED-02. Each test pins the CURRENT behaviour (D1-D3 are not signed off, so the
    // business behaviour is not changed here); the verdict and the acceptance criterion are in MANAGED-BILLING-INVARIANTS.md.

    /// <summary>
    /// H2 "Confirmar starts charging a month late". Confirmed on 10 Nov, the plan starts on 1 Nov (UTC): the statement being
    /// prepared in November for October's charges (any October charge, e.g. Azure in arrears) carries no fee, so its
    /// first fee is on the next invoice (November's charges). A charge of the confirmation month itself (a license billed in
    /// advance, dated November) is charged on the November invoice. So "a month late" holds for charges of the previous month
    /// only, and charging them would be the retroactive charge D2 forbids.
    /// </summary>
    [Fact]
    public async Task H2_ConfirmingInNovember_ChargesNovembersCharges_NotTheOctoberChargesOfTheStatementPreparedInNovember()
    {
        var (org, business, _) = await SeedAsync();
        var plan = await EnrollAsync(org, business, 10m, Utc(2025, 3, 1), status: ManagedPlanEnrollmentStatus.PendingConfirmation);
        _clock.SetUtcNow(Utc(2026, 11, 10, 15));

        var confirmed = await PostAsync(org, plan.Id, "confirm", new ConfirmManagedPlanRequest(await StampAsync(plan.Id)));

        Assert.Equal((ManagedPlanEnrollmentStatus.Active, Utc(2026, 11, 1)), (confirmed.Status, confirmed.StartsAt));
        // November invoice, October's service: no fee (the statement drafted in the confirmation month).
        Assert.Empty(await FeesAsync(org, new MsCharge(false, 100m, Day(2026, 10, 1), Day(2026, 10, 31))));
        // A charge dated in November (in advance) is charged in full although the plan was confirmed on the 10th.
        Assert.Equal([10.00m], await FeesAsync(org, new MsCharge(false, 100m, Day(2026, 11, 1), Day(2026, 11, 30))));
    }

    /// <summary>
    /// H3 "with ChargeFrozenPercent, Finalizar on a legacy plan ignores D1". A backfilled plan pending confirmation IS charged
    /// with D2 = ChargeFrozenPercent, but EndFor treats every non-Active plan as "never charged": it ends now and becomes Ended,
    /// and ChargedInAsync skips Ended. So it stops being charged at once, for the current month and even for the previous
    /// month's charges whose statement is not generated yet, while an Active plan ended at the same instant is charged to the
    /// end of the month (D1 = EndOfCurrentMonth).
    /// </summary>
    [Fact]
    public async Task H3_ChargeFrozenPercent_EndingALegacyPlan_EndsItNow_AndStopsItsCharges_IgnoringD1()
    {
        _factory.Dispose();
        _factory = new ApiFactory { Clock = _clock, Settings = new() { ["ManagedServices:LegacyPurchases"] = "ChargeFrozenPercent" } };
        var (org, business, _) = await SeedAsync();
        var legacy = await EnrollAsync(org, business, 10m, Utc(2025, 3, 1), status: ManagedPlanEnrollmentStatus.PendingConfirmation);
        _clock.SetUtcNow(Utc(2026, 11, 10, 15));
        // Charged as if active before "Finalizar".
        Assert.Equal([10.00m], await FeesAsync(org, new MsCharge(false, 100m, Day(2026, 11, 1), Day(2026, 11, 30))));

        var ended = await PostAsync(org, legacy.Id, "end", new EndManagedPlanRequest(await StampAsync(legacy.Id)));

        Assert.Equal((ManagedPlanEnrollmentStatus.Ended, Utc(2026, 11, 10, 15)), (ended.Status, ended.EndsAt));
        Assert.Empty(await FeesAsync(org, new MsCharge(false, 100m, Day(2026, 11, 1), Day(2026, 11, 30))));
        Assert.Empty(await FeesAsync(org, new MsCharge(false, 100m, Day(2026, 10, 1), Day(2026, 10, 31))));

        // The same instant on an Active plan: D1 applies (end of November) and November is charged.
        var active = await EnrollAsync(org, business, 10m, Utc(2025, 3, 1), line: ManagedServiceLine.Microsoft365);
        var activeEnded = await PostAsync(org, active.Id, "end", new EndManagedPlanRequest(await StampAsync(active.Id)));
        Assert.Equal((ManagedPlanEnrollmentStatus.Active, Utc(2026, 11, 30, 23, 59, 59)), (activeEnded.Status, activeEnded.EndsAt));
        Assert.Equal([10.00m], await FeesAsync(org, new MsCharge(false, 100m, Day(2026, 11, 1), Day(2026, 11, 30))));
    }

    /// <summary>
    /// H4 "NextPeriod with anniversary charges depends on when the draft is regenerated". The old plan (10 %) ends on 31 Oct;
    /// the new one (25 %) is delivered on 22 Oct and, with NextPeriod, starts on 1 Nov. An anniversary charge 15 Oct - 14 Nov
    /// overlaps both: the same invoice's draft charges 10 % if generated before the delivery and 25 % if regenerated after it
    /// (the plan that started last takes the charge). Approving the draft freezes whichever it was.
    /// </summary>
    [Fact]
    public async Task H4_NextPeriod_AnAnniversaryChargeAcrossTheChange_IsChargedByWhicheverPlanExistsWhenTheDraftIsRegenerated()
    {
        var (org, business, vip) = await SeedAsync();
        await EnrollAsync(org, business, 10m, Utc(2026, 1, 1), ManagedPlanEnrollments.EndOfMonth(Utc(2026, 10, 1)));
        var invoice = await InvoiceAsync(org, new MsCharge(false, 100m, Day(2026, 10, 15), Day(2026, 11, 14)));

        _clock.SetUtcNow(Utc(2026, 10, 21, 12));
        Assert.Equal([10.00m], await GenerateFeesAsync(invoice));

        _clock.SetUtcNow(Utc(2026, 10, 22, 12));
        var start = await _factory.WithDbAsync(db => ManagedPlanEnrollments.StartForNewPlanAsync(db, org, ManagedServiceLine.Microsoft365, Guid.Empty,
            new ManagedServicesOptions(), _clock.GetUtcNow(), CancellationToken.None));
        Assert.Equal(Utc(2026, 11, 1), start);
        await EnrollAsync(org, vip, 25m, start);

        _clock.SetUtcNow(Utc(2026, 10, 23, 12));
        Assert.Equal([25.00m], await GenerateFeesAsync(invoice));
        // A monthly charge aligned to the calendar month does not depend on it: always the old plan.
        Assert.Equal([10.00m], await FeesAsync(org, new MsCharge(false, 100m, Day(2026, 10, 1), Day(2026, 10, 31))));
    }
}
