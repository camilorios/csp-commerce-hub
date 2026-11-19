using CspCommerce.Api.Billing;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Marketplace;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Tests.Infrastructure;
using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CspCommerce.Api.Tests;

/// <summary>
/// MANAGED-02 verification against the real engine and database (SQLite, or PostgreSQL with CSPCH_TEST_POSTGRES):
/// property-based tests (FsCheck 3.6.0) of the invariants of docs/integrations/MANAGED-BILLING-INVARIANTS.md that need
/// <see cref="BillingService.GenerateDraftStatementsAsync"/>, <see cref="ManagedPlanEnrollments.ChargedInAsync"/> and
/// <see cref="ManagedPlanEnrollments.StartForNewPlanAsync"/>. Each case seeds fresh organizations and a fresh invoice in one
/// database, so the cases are few (the pure rules run thousands in <see cref="ManagedBillingInvariantTests"/>).
/// </summary>
public sealed class ManagedBillingStatementPropertyTests : IDisposable
{
    private readonly ApiFactory _factory = new();
    private Dictionary<(ManagedServiceLine Line, decimal Percent), Guid>? _plans;

    public void Dispose() => _factory.Dispose();

    private static readonly DateTimeOffset Origin = ManagedBillingInvariantTests.Origin;

    private async Task<Dictionary<(ManagedServiceLine Line, decimal Percent), Guid>> PlansAsync()
    {
        return _plans ??= await _factory.WithDbAsync(async db =>
        {
            var category = new ProductCategory { Name = "Servicios administrados", Slug = "sa-" + Guid.NewGuid().ToString("N")[..8] };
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
            return items.ToDictionary(i => (i.ServiceLine!.Value, i.PercentOfStatement!.Value), i => i.Id);
        });
    }

    // ------------------------------------------------------------------------------------------------ generators

    /// <summary>One customer's enrollments: per service line, optionally an ended plan, and optionally an open one after it.</summary>
    public sealed record LinePlans(ManagedServiceLine Line, int? EndedStartMonth, int EndedLength, decimal EndedPercent, int? OpenStartDay,
        decimal OpenPercent, bool OpenPending, bool OpenIsBackfill);

    public sealed record Charge(bool Azure, decimal Amount, int StartDay, int Length);

    public sealed record Customer(List<LinePlans> Lines, List<Charge> Charges, bool Synced);

    private static readonly Gen<decimal> TemplatePercent = Gen.Elements(10m, 15m, 25m);

    private static readonly Gen<LinePlans> LinePlansGen =
        from line in Gen.Elements(ManagedServiceLine.Microsoft365, ManagedServiceLine.Azure)
        from endedStart in Gen.Frequency((1, Gen.Constant<int?>(null)), (2, Gen.Choose(0, 8).Select(m => (int?)m)))
        from endedLength in Gen.Choose(0, 3)
        from endedPercent in TemplatePercent
        from openStart in Gen.Frequency((1, Gen.Constant<int?>(null)), (2, Gen.Choose(0, 330).Select(d => (int?)d)))
        from openPercent in TemplatePercent
        from pending in Gen.Frequency((3, Gen.Constant(false)), (1, Gen.Constant(true)))
        from backfill in Gen.Elements(false, true)
        select new LinePlans(line, endedStart, endedLength, endedPercent, openStart, openPercent, pending, backfill);

    private static readonly Gen<Charge> ChargeGen =
        from azure in Gen.Elements(false, true)
        from cents in Gen.Frequency((5, Gen.Choose(1, 300_000)), (1, Gen.Choose(-100_000, -1)))
        from start in Gen.Choose(0, 330)
        from length in Gen.Elements(0, 29, 30, 364)
        select new Charge(azure, cents / 100m, start, length);

    private static readonly Gen<Customer> CustomerGen =
        from lines in Gen.Choose(0, 2).SelectMany(n => Gen.ListOf(LinePlansGen, n))
        from charges in Gen.Choose(1, 8).SelectMany(n => Gen.ListOf(ChargeGen, n))
        from synced in Gen.Frequency((5, Gen.Constant(true)), (1, Gen.Constant(false)))
        select new Customer(lines.DistinctBy(l => l.Line).ToList(), charges.ToList(), synced);

    private static readonly Arbitrary<List<Customer>> Customers =
        Arb.From(Gen.Choose(1, 3).SelectMany(n => Gen.ListOf(CustomerGen, n)).Select(l => l.ToList()));

    // ------------------------------------------------------------------------------------------------ helpers

    private sealed record Seeded(Guid InvoiceId, List<(Guid? OrgId, Customer Customer)> Orgs, List<ManagedPlanEnrollment> Enrollments);

    private async Task<Seeded> SeedAsync(List<Customer> customers)
    {
        var plans = await PlansAsync();
        return await _factory.WithDbAsync(async db =>
        {
            var orgs = new List<(Guid? OrgId, Customer Customer)>();
            var enrollments = new List<ManagedPlanEnrollment>();
            var invoice = new PartnerInvoice
            {
                InvoiceNumber = "G" + Guid.NewGuid().ToString("N")[..9].ToUpperInvariant(),
                IngestStatus = InvoiceIngestStatus.Ingested,
                Currency = "USD",
            };
            db.PartnerInvoices.Add(invoice);
            var reconciliation = new List<ReconciliationLine>();
            foreach (var c in customers)
            {
                var tenant = Guid.NewGuid();
                Organization? org = null;
                if (c.Synced)
                {
                    org = new Organization { Name = "Prop " + Guid.NewGuid(), CountryCode = "GT", PartnerCenterTenantId = tenant };
                    db.Organizations.Add(org);
                    foreach (var l in c.Lines)
                    {
                        if (l.EndedStartMonth is { } m)
                        {
                            var start = Origin.AddMonths(m).AddDays(9);
                            enrollments.Add(Enrollment(org.Id, l.Line, plans[(l.Line, l.EndedPercent)], l.EndedPercent, start,
                                ManagedPlanEnrollmentStatus.Active, ManagedPlanEnrollmentOrigin.Purchase,
                                ManagedPlanEnrollments.EndOfMonth(start.AddMonths(l.EndedLength))));
                        }
                        if (l.OpenStartDay is { } d)
                        {
                            var start = Origin.AddDays(d).AddHours(13);
                            enrollments.Add(Enrollment(org.Id, l.Line, plans[(l.Line, l.OpenPercent)], l.OpenPercent, start,
                                l.OpenPending ? ManagedPlanEnrollmentStatus.PendingConfirmation : ManagedPlanEnrollmentStatus.Active,
                                l.OpenIsBackfill ? ManagedPlanEnrollmentOrigin.Backfill : ManagedPlanEnrollmentOrigin.Purchase, null));
                        }
                    }
                }
                orgs.Add((org?.Id, c));
                foreach (var ch in c.Charges)
                {
                    var start = Origin.AddDays(ch.StartDay);
                    reconciliation.Add(new ReconciliationLine
                    {
                        PartnerInvoiceId = invoice.Id,
                        CustomerTenantId = tenant,
                        OrganizationId = org?.Id,
                        ProductId = ch.Azure ? BillingCategories.AzurePlanProductId : "CFQ7TTC0LH18",
                        SkuId = "0001",
                        ProductName = ch.Azure ? "Azure plan" : "Microsoft 365 Business Basic",
                        ChargeType = ch.Amount < 0 ? "cancel" : "new",
                        Subtotal = ch.Amount,
                        Total = ch.Amount,
                        Currency = "USD",
                        ChargeStartDate = start,
                        ChargeEndDate = start.AddDays(ch.Length),
                    });
                }
            }
            // As the ingestion leaves it: the invoice's period spans all its charges.
            invoice.BillingPeriodStart = reconciliation.Min(l => l.ChargeStartDate);
            invoice.BillingPeriodEnd = reconciliation.Max(l => l.ChargeEndDate);
            db.ReconciliationLines.AddRange(reconciliation);
            db.ManagedPlanEnrollments.AddRange(enrollments);
            await db.SaveChangesAsync();
            return new Seeded(invoice.Id, orgs, enrollments);
        });
    }

    private static ManagedPlanEnrollment Enrollment(Guid orgId, ManagedServiceLine line, Guid itemId, decimal percent, DateTimeOffset start,
        ManagedPlanEnrollmentStatus status, ManagedPlanEnrollmentOrigin origin, DateTimeOffset? endsAt) => new()
        {
            OrganizationId = orgId,
            ServiceLine = line,
            CatalogItemId = itemId,
            PlanName = "Plan",
            PercentOfStatement = percent,
            PercentBase = line,
            Status = status,
            Origin = origin,
            StartsAt = start,
            EndsAt = endsAt,
        };

    private async Task GenerateAsync(Guid invoiceId)
    {
        using var scope = _factory.Services.CreateScope();
        var billing = scope.ServiceProvider.GetRequiredService<BillingService>();
        await _factory.WithDbAsync(db => billing.GenerateDraftStatementsAsync(db, invoiceId, CancellationToken.None));
    }

    private Task<List<CustomerStatement>> StatementsAsync(Guid invoiceId) =>
        _factory.WithDbAsync(db => db.CustomerStatements.AsNoTracking().Include(s => s.Lines).Where(s => s.PartnerInvoiceId == invoiceId).ToListAsync());

    /// <summary>Checks I3, I4, I5 and I6 on the statements of the invoice; null when they hold, else what broke.</summary>
    private async Task<string?> CheckAsync(Seeded seeded)
    {
        var statements = await StatementsAsync(seeded.InvoiceId);
        var reconciliation = await _factory.WithDbAsync(db => db.ReconciliationLines.AsNoTracking().Where(l => l.PartnerInvoiceId == seeded.InvoiceId).ToListAsync());
        var invoice = await _factory.WithDbAsync(db => db.PartnerInvoices.AsNoTracking().SingleAsync(i => i.Id == seeded.InvoiceId));
        var billed = statements.SelectMany(s => s.Lines.Where(l => !l.IsDeleted && l.ReconciliationLineId != null)).ToList();
        foreach (var r in reconciliation)
        {
            var copies = billed.Count(l => l.ReconciliationLineId == r.Id);
            // I4: each Microsoft charge of a synced customer is in exactly one statement line; an unsynced one is in none.
            if (copies != (r.OrganizationId is null ? 0 : 1))
            {
                return $"I4: reconciliation line {r.Id} ({r.Subtotal}) is in {copies} statement lines";
            }
        }
        foreach (var s in statements)
        {
            var live = s.Lines.Where(l => !l.IsDeleted).ToList();
            if (s.RevenueUsd != live.Sum(l => l.RevenueUsd) || s.CostUsd != live.Sum(l => l.CostUsd))
            {
                return $"I5: statement {s.Number} total {s.RevenueUsd} vs lines {live.Sum(l => l.RevenueUsd)}";
            }
            if (live.Count(l => l.ReconciliationLineId is not null) != reconciliation.Count(r => r.OrganizationId == s.OrganizationId))
            {
                return $"I4: statement {s.Number} does not hold exactly its customer's charges";
            }
            // I3 + I6: the managed lines are exactly the ones of the active enrollments in force, at their frozen percentage.
            var (periodStart, periodEnd) = BillingService.ManagedPeriod(invoice, reconciliation.Where(r => r.OrganizationId == s.OrganizationId), DateTimeOffset.UtcNow);
            var plans = seeded.Enrollments.Where(e => e.OrganizationId == s.OrganizationId && e.IsChargedIn(periodStart, periodEnd, false))
                .OrderBy(e => e.ServiceLine).ThenBy(e => e.StartsAt)
                .Select(e => new ActiveManagedPlan(e.CatalogItemId, Guid.Empty, e.PlanName, e.ServiceLine, e.PercentOfStatement, e.PercentBase, e.StartsAt, e.EndsAt, e.Id))
                .ToList();
            var expected = ManagedServicePlans.BuildStatementLines(plans, live.Where(l => l.Category != StatementLineCategory.ManagedService).ToList(), "USD")
                .Select(l => (l.RevenueUsd, l.Description)).Order().ToList();
            var actual = live.Where(l => l.Category == StatementLineCategory.ManagedService).Select(l => (l.RevenueUsd, l.Description)).Order().ToList();
            if (!expected.SequenceEqual(actual))
            {
                return $"I3/I6: statement {s.Number} managed lines [{string.Join(" | ", actual)}] expected [{string.Join(" | ", expected)}]";
            }
            var pending = seeded.Enrollments.Where(e => e.OrganizationId == s.OrganizationId && e.Status == ManagedPlanEnrollmentStatus.PendingConfirmation).ToList();
            if (pending.Count > 0 && actual.Count > plans.Count)
            {
                return "I3: a pending-confirmation plan was charged";
            }
        }
        return null;
    }

    /// <summary>
    /// I3, I4, I5, I6 end to end: for random customers (synced or not), enrollments (ended, active, pending confirmation,
    /// backfilled) and Microsoft charges (licenses, Azure, credits, annual terms) of one invoice, the draft statements put each
    /// charge in exactly one statement line, total the sum of their lines, charge exactly the active enrollments' frozen
    /// percentage (never a pending one), and stay so after the catalog doubles every percentage and the drafts are rebuilt.
    /// </summary>
    [Property(MaxTest = 25)]
    public Property Statements_ChargeEachChargeOnce_AtTheFrozenPercent_AndTotalTheirLines() => Prop.ForAll(Customers, customers =>
    {
        var seeded = SeedAsync(customers).GetAwaiter().GetResult();
        GenerateAsync(seeded.InvoiceId).GetAwaiter().GetResult();
        var first = CheckAsync(seeded).GetAwaiter().GetResult();
        if (first is not null)
        {
            return false.Label(first);
        }
        // Editing the catalog after the purchase changes nothing already bought, and a rebuild never duplicates a charge.
        _factory.WithDbAsync(async db =>
        {
            foreach (var item in await db.CatalogItems.Where(i => i.PricingModel == CatalogPricingModel.PercentOfStatement).ToListAsync())
            {
                item.PercentOfStatement *= 2;
            }
            return await db.SaveChangesAsync();
        }).GetAwaiter().GetResult();
        GenerateAsync(seeded.InvoiceId).GetAwaiter().GetResult();
        var rebuilt = CheckAsync(seeded).GetAwaiter().GetResult();
        _factory.WithDbAsync(async db =>
        {
            foreach (var item in await db.CatalogItems.Where(i => i.PricingModel == CatalogPricingModel.PercentOfStatement).ToListAsync())
            {
                item.PercentOfStatement /= 2;
            }
            return await db.SaveChangesAsync();
        }).GetAwaiter().GetResult();
        return (rebuilt is null).Label(rebuilt ?? "");
    });

    /// <summary>
    /// D3 for any ending (D1 mode, date) and delivery instant of the next plan: with NextPeriod the new plan starts at the
    /// first instant of the month after the previous plan's end (or at delivery, if that is later), so no calendar month
    /// charges both; with SamePeriod it starts at delivery and, in the months both overlap, only the new plan takes a charge.
    /// Either way every monthly charge of the line is in exactly one plan's base (I1) and none after the old plan's end (I2).
    /// </summary>
    [Property(MaxTest = 40)]
    public Property D3_ANewPlanAfterAnEnd_NeverChargesAMonthTwice() => Prop.ForAll(Arb.From(
            from startDay in Gen.Choose(0, 300)
            from endAfter in Gen.Choose(0, 120)
            from chosenDate in Gen.Elements(false, true)
            from deliverAfter in Gen.Choose(0, 120)
            from samePeriod in Gen.Elements(false, true)
            select (startDay, endAfter, chosenDate, deliverAfter, samePeriod)),
        c =>
        {
            var (startDay, endAfter, chosenDate, deliverAfter, samePeriod) = c;
            var plans = PlansAsync().GetAwaiter().GetResult();
            var options = new ManagedServicesOptions
            {
                EndMode = chosenDate ? ManagedPlanEndMode.ChosenDate : ManagedPlanEndMode.EndOfCurrentMonth,
                NewPlanStart = samePeriod ? ManagedNewPlanStart.SamePeriod : ManagedNewPlanStart.NextPeriod,
            };
            var oldStart = Origin.AddDays(startDay).AddHours(7);
            var endedAt = oldStart.AddDays(endAfter).AddHours(5);
            var delivered = endedAt.AddDays(deliverAfter).AddMinutes(17);
            var old = new ManagedPlanEnrollment
            {
                ServiceLine = ManagedServiceLine.Microsoft365,
                CatalogItemId = plans[(ManagedServiceLine.Microsoft365, 10m)],
                PlanName = "Business",
                PercentOfStatement = 10m,
                PercentBase = ManagedServiceLine.Microsoft365,
                Status = ManagedPlanEnrollmentStatus.Active,
                Origin = ManagedPlanEnrollmentOrigin.Purchase,
                StartsAt = oldStart,
            };
            var (endsAt, error) = ManagedPlanEnrollments.EndFor(old, options, DateOnly.FromDateTime(endedAt.UtcDateTime.AddDays(10)), endedAt);
            if (endsAt is null)
            {
                return false.Label($"EndFor refused a date 10 days ahead: {error}");
            }
            old.EndsAt = endsAt;
            var start = _factory.WithDbAsync(async db =>
            {
                var org = new Organization { Name = "D3 " + Guid.NewGuid(), CountryCode = "GT" };
                db.Organizations.Add(org);
                old.OrganizationId = org.Id;
                db.ManagedPlanEnrollments.Add(old);
                await db.SaveChangesAsync();
                return await ManagedPlanEnrollments.StartForNewPlanAsync(db, org.Id, ManagedServiceLine.Microsoft365, Guid.Empty, options, delivered,
                    CancellationToken.None);
            }).GetAwaiter().GetResult();
            var expectedStart = samePeriod || endsAt < ManagedPlanEnrollments.StartOfMonth(delivered)
                ? delivered
                : Max(ManagedPlanEnrollments.StartOfNextMonth(endsAt.Value), delivered);
            if (start != expectedStart)
            {
                return false.Label($"new plan starts {start:O}, expected {expectedStart:O} (old ends {endsAt:O}, delivered {delivered:O})");
            }
            var both = new List<ActiveManagedPlan>
            {
                new(old.CatalogItemId, Guid.Empty, "Business", ManagedServiceLine.Microsoft365, 10m, ManagedServiceLine.Microsoft365, old.StartsAt, old.EndsAt),
                new(old.CatalogItemId, Guid.Empty, "VIP", ManagedServiceLine.Microsoft365, 25m, ManagedServiceLine.Microsoft365, start),
            };
            // Calendar-month license charges (start and end dates of the month at 00:00 UTC, as Partner Center writes them).
            var months = Enumerable.Range(0, 20).Select(m =>
            {
                var from = ManagedPlanEnrollments.StartOfMonth(oldStart).AddMonths(m);
                return new StatementLine
                {
                    Kind = StatementLineKind.Charge,
                    Category = StatementLineCategory.License,
                    Description = from.ToString("yyyy-MM"),
                    PricingBasis = "catalog",
                    RevenueUsd = 100m,
                    ChargeStartDate = from,
                    ChargeEndDate = from.AddMonths(1).AddDays(-1),
                };
            }).ToList();
            var bases = ManagedServicePlans.AttributeBases(both, months);
            foreach (var month in months)
            {
                var owners = bases.Count(b => b.Contains(month));
                var inForce = both.Any(p => p.Covers(month.ChargeStartDate, month.ChargeEndDate));
                if (owners != (inForce ? 1 : 0))
                {
                    return false.Label($"{month.Description}: {owners} plans charge it");
                }
                if (bases[0].Contains(month) && month.ChargeStartDate > old.EndsAt)
                {
                    return false.Label($"{month.Description}: the ended plan charges after its end");
                }
                if (!samePeriod && bases[0].Contains(month) == false && bases[1].Contains(month) && month.ChargeEndDate < start)
                {
                    return false.Label($"{month.Description}: the new plan charges a month before its start");
                }
            }
            if (!samePeriod && months.Any(m => both[0].Covers(m.ChargeStartDate, m.ChargeEndDate) && both[1].Covers(m.ChargeStartDate, m.ChargeEndDate)))
            {
                return false.Label("NextPeriod: a calendar month is covered by both plans");
            }
            return true.ToProperty();
        });

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;
}
