using CspCommerce.Api.Domain;
using CspCommerce.Api.Marketplace;
using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;

namespace CspCommerce.Api.Tests;

/// <summary>
/// MANAGED-02 verification: property-based tests (FsCheck 3.6.0, BSD-3-Clause) of the billing invariants listed in
/// docs/integrations/MANAGED-BILLING-INVARIANTS.md, over <see cref="ManagedServicePlans.BuildStatementLines"/> and the
/// pure enrollment rules (<see cref="ManagedPlanEnrollment.IsChargedIn"/>, <see cref="ManagedPlanEnrollments.EndFor"/>,
/// <see cref="ManagedPlanEnrollments.Confirm"/>). Each property states the invariant it checks (I1..I6). The generators
/// mix plans of both service lines (including a percentage base of the other line), overlapping and ended plans, charges
/// of every category with and without dates, credits (negative amounts), annual charges that cross months, manual
/// adjustments and deleted lines. A failing case is shrunk to a minimal counterexample (fewer plans and charges).
/// </summary>
public sealed class ManagedBillingInvariantTests
{
    internal static readonly DateTimeOffset Origin = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public sealed record Scenario(List<ActiveManagedPlan> Plans, List<StatementLine> Charges)
    {
        public override string ToString() =>
            "Plans: [" + string.Join("; ", Plans.Select(p => $"{p.ServiceLine}/{p.PercentBase} {p.Percent}% {p.Since:yyyy-MM-dd HH:mm}..{p.Until:yyyy-MM-dd HH:mm}")) +
            "] Charges: [" + string.Join("; ", Charges.Select(c => $"{c.Kind}/{c.Category}{(c.IsDeleted ? "/deleted" : "")} {c.RevenueUsd} " +
                                                                     $"{c.ChargeStartDate:yyyy-MM-dd HH:mm}..{c.ChargeEndDate:yyyy-MM-dd HH:mm}")) + "]";
    }

    // ------------------------------------------------------------------------------------------------ generators

    private static readonly Gen<decimal> Percent = Gen.Elements(0m, 0.5m, 10m, 12.5m, 15m, 25m, 33.33m, 100m);

    /// <summary>An instant within 2026-2027 (minutes resolution), so starts, ends and charges collide often.</summary>
    private static readonly Gen<DateTimeOffset> Instant =
        Gen.Frequency(
            (3, Gen.Choose(0, 23).Select(m => Origin.AddMonths(m))), // first instant of a month (UTC)
            (2, Gen.Choose(0, 23).Select(m => Origin.AddMonths(m + 1).AddSeconds(-1))), // last second of a month
            (3, Gen.Choose(0, 700).SelectMany(d => Gen.Choose(0, 24 * 60 - 1).Select(min => Origin.AddDays(d).AddMinutes(min)))));

    internal static readonly Gen<ActiveManagedPlan> Plan =
        from line in Gen.Elements(ManagedServiceLine.Microsoft365, ManagedServiceLine.Azure)
        from otherBase in Gen.Frequency((5, Gen.Constant(false)), (1, Gen.Constant(true)))
        from percent in Percent
        from since in Instant
        from days in Gen.Frequency((2, Gen.Constant<int?>(null)), (3, Gen.Choose(0, 400).Select(d => (int?)d)))
        select new ActiveManagedPlan(Guid.NewGuid(), Guid.NewGuid(), "Plan", line, percent,
            otherBase ? (line == ManagedServiceLine.Azure ? ManagedServiceLine.Microsoft365 : ManagedServiceLine.Azure) : line,
            since, days is { } d ? ManagedPlanEnrollments.EndOfMonth(since.AddDays(d)) : null, Guid.NewGuid());

    private static readonly Gen<decimal> Amount =
        Gen.Frequency(
            (6, Gen.Choose(1, 500_000).Select(c => c / 100m)), // positive charge
            (2, Gen.Choose(-200_000, -1).Select(c => c / 100m)), // credit note
            (1, Gen.Choose(1, 9).Select(c => c * 0.005m))); // half-cent amounts: rounding

    internal static readonly Gen<StatementLine> Charge =
        from kind in Gen.Frequency((9, Gen.Constant(StatementLineKind.Charge)), (1, Gen.Constant(StatementLineKind.Adjustment)))
        from category in Gen.Frequency((5, Gen.Constant(StatementLineCategory.License)), (4, Gen.Constant(StatementLineCategory.AzureConsumption)),
            (1, Gen.Constant(StatementLineCategory.ManagedService)), (1, Gen.Constant(StatementLineCategory.Adjustment)))
        from amount in Amount
        from start in Instant.Select(i => new DateTimeOffset(i.UtcDateTime.Date, TimeSpan.Zero))
        from length in Gen.Elements(0, 1, 14, 29, 30, 364, 365) // a day, a prorated span, a month, an NCE annual term
        from dated in Gen.Frequency((1, Gen.Constant(0)), (1, Gen.Constant(1)), (1, Gen.Constant(2)), (12, Gen.Constant(3)))
        from deleted in Gen.Frequency((15, Gen.Constant(false)), (1, Gen.Constant(true)))
        select new StatementLine
        {
            Kind = kind,
            Category = category,
            Description = "charge",
            PricingBasis = "catalog",
            CostUsd = amount,
            RevenueUsd = amount,
            Quantity = 1,
            IsDeleted = deleted,
            // 3: both dates; 2: only the start; 1: only the end; 0: undated.
            ChargeStartDate = dated is 3 or 2 ? start : null,
            ChargeEndDate = dated is 3 or 1 ? start.AddDays(length) : null,
        };

    private static IEnumerable<Scenario> Shrink(Scenario s)
    {
        for (var i = 0; i < s.Plans.Count; i++)
        {
            yield return s with { Plans = s.Plans.Where((_, j) => j != i).ToList() };
        }
        for (var i = 0; i < s.Charges.Count; i++)
        {
            yield return s with { Charges = s.Charges.Where((_, j) => j != i).ToList() };
        }
        for (var i = 0; i < s.Charges.Count; i++)
        {
            var c = s.Charges[i];
            if (c.RevenueUsd != Math.Sign(c.RevenueUsd) * 100m)
            {
                var simpler = Copy(c);
                simpler.RevenueUsd = simpler.CostUsd = Math.Sign(c.RevenueUsd) * 100m;
                yield return s with { Charges = s.Charges.Select((x, j) => j == i ? simpler : x).ToList() };
            }
        }
    }

    internal static StatementLine Copy(StatementLine c) => new()
    {
        Kind = c.Kind,
        Category = c.Category,
        Description = c.Description,
        PricingBasis = c.PricingBasis,
        CostUsd = c.CostUsd,
        RevenueUsd = c.RevenueUsd,
        Quantity = c.Quantity,
        IsDeleted = c.IsDeleted,
        ChargeStartDate = c.ChargeStartDate,
        ChargeEndDate = c.ChargeEndDate,
    };

    internal static Arbitrary<Scenario> Scenarios(int maxPlans = 5, int maxCharges = 14) => Arb.From(
        from plans in Gen.Choose(0, maxPlans).SelectMany(n => Gen.ListOf(Plan, n))
        from charges in Gen.Choose(0, maxCharges).SelectMany(n => Gen.ListOf(Charge, n))
        select new Scenario(plans.ToList(), charges.ToList()),
        Shrink);

    // ------------------------------------------------------------------------------------------------ helpers

    private static StatementLineCategory BaseCategory(ManagedServiceLine line) =>
        line == ManagedServiceLine.Azure ? StatementLineCategory.AzureConsumption : StatementLineCategory.License;

    /// <summary>The charge's effective interval as <see cref="ActiveManagedPlan.Covers"/> reads it (a missing date takes the other).</summary>
    private static (DateTimeOffset? Start, DateTimeOffset? End) Interval(StatementLine c) =>
        (c.ChargeStartDate ?? c.ChargeEndDate, c.ChargeEndDate ?? c.ChargeStartDate);

    /// <summary>
    /// Independent oracle of the base of each plan, written from the rule in plain words: a charge counts for a plan when it
    /// is a live Microsoft charge of the plan's base category whose period overlaps the plan's, and no other plan of the same
    /// service line that also qualifies started later (ties: the first one listed).
    /// </summary>
    private static decimal[] OracleBases(Scenario s)
    {
        bool Qualifies(ActiveManagedPlan p, StatementLine c)
        {
            if (c.Kind != StatementLineKind.Charge || c.IsDeleted || c.Category != BaseCategory(p.PercentBase))
            {
                return false;
            }
            var (start, end) = Interval(c);
            if (start is null)
            {
                return true; // undated: counts for every plan in force in the statement's period
            }
            return p.Since <= end && (p.Until is null || p.Until >= start);
        }
        var bases = new decimal[s.Plans.Count];
        foreach (var c in s.Charges)
        {
            foreach (var line in new[] { ManagedServiceLine.Microsoft365, ManagedServiceLine.Azure })
            {
                int? owner = null;
                for (var i = 0; i < s.Plans.Count; i++)
                {
                    if (s.Plans[i].ServiceLine == line && Qualifies(s.Plans[i], c) && (owner is null || s.Plans[i].Since > s.Plans[owner.Value].Since))
                    {
                        owner = i;
                    }
                }
                if (owner is { } o)
                {
                    bases[o] += c.RevenueUsd;
                }
            }
        }
        return bases;
    }

    // ------------------------------------------------------------------------------------------------ I1: no double charge

    /// <summary>
    /// I1. Every Microsoft charge is in the base of at most one plan per service line (never charged twice by the same line),
    /// and a charge some plan of the line qualifies for is never lost. Managed-service lines, adjustments and deleted lines are
    /// never a base.
    /// </summary>
    [Property(MaxTest = 2000)]
    public Property I1_EachChargeIsInTheBaseOfAtMostOnePlanPerServiceLine() => Prop.ForAll(Scenarios(), s =>
    {
        var bases = ManagedServicePlans.AttributeBases(s.Plans, s.Charges);
        foreach (var c in s.Charges)
        {
            foreach (var line in new[] { ManagedServiceLine.Microsoft365, ManagedServiceLine.Azure })
            {
                var owners = Enumerable.Range(0, s.Plans.Count).Count(i => s.Plans[i].ServiceLine == line && bases[i].Contains(c));
                var eligible = c.Kind == StatementLineKind.Charge && !c.IsDeleted && s.Plans.Any(p => p.ServiceLine == line &&
                    BaseCategory(p.PercentBase) == c.Category && p.Covers(c.ChargeStartDate, c.ChargeEndDate));
                if (owners > 1 || owners != (eligible ? 1 : 0))
                {
                    return false.Label($"charge {c.RevenueUsd} {c.Category} owned by {owners} plans of {line} (eligible {eligible})");
                }
            }
            if ((c.Kind != StatementLineKind.Charge || c.IsDeleted || c.Category is StatementLineCategory.ManagedService or StatementLineCategory.Adjustment) &&
                bases.Any(b => b.Contains(c)))
            {
                return false.Label("a non-billable line entered a base");
            }
        }
        return true.ToProperty();
    });

    /// <summary>I1 (statement level): the bases match the independent oracle, plan by plan.</summary>
    [Property(MaxTest = 2000)]
    public Property I1_BasesMatchTheIndependentOracle() => Prop.ForAll(Scenarios(), s =>
    {
        var expected = OracleBases(s);
        var actual = ManagedServicePlans.AttributeBases(s.Plans, s.Charges).Select(b => b.Sum(l => l.RevenueUsd)).ToArray();
        return expected.SequenceEqual(actual).Label($"oracle [{string.Join(", ", expected)}] vs engine [{string.Join(", ", actual)}]");
    });

    /// <summary>
    /// I1 (rebuild): recalculating with the statement's own managed-service lines, adjustments and deleted lines present gives
    /// the same managed lines: a rebuild of the draft never charges the fee on the fee, nor twice.
    /// </summary>
    [Property(MaxTest = 1000)]
    public Property I1_RebuildingWithItsOwnManagedLinesIsIdempotent() => Prop.ForAll(Scenarios(), s =>
    {
        var first = ManagedServicePlans.BuildStatementLines(s.Plans, s.Charges, "USD");
        var second = ManagedServicePlans.BuildStatementLines(s.Plans, s.Charges.Concat(first).ToList(), "USD");
        return first.Select(l => (l.RevenueUsd, l.Description)).SequenceEqual(second.Select(l => (l.RevenueUsd, l.Description))).ToProperty();
    });

    // ------------------------------------------------------------------------------------------------ I2: nothing after EndsAt

    /// <summary>
    /// I2. A plan is never charged on a dated charge that starts after its EndsAt, nor on one that ended before it started; a
    /// plan whose every charge starts after EndsAt adds no line. (Undated charges: see I2 in the invariants document.)
    /// </summary>
    [Property(MaxTest = 2000)]
    public Property I2_AnEndedPlanIsNeverChargedOnChargesAfterItsEnd() => Prop.ForAll(Scenarios(), s =>
    {
        var bases = ManagedServicePlans.AttributeBases(s.Plans, s.Charges);
        for (var i = 0; i < s.Plans.Count; i++)
        {
            var plan = s.Plans[i];
            foreach (var c in bases[i])
            {
                var (start, end) = Interval(c);
                if (start is not null && plan.Until is { } until && start > until)
                {
                    return false.Label($"plan ended {until:O} charged on a charge starting {start:O}");
                }
                if (end is not null && end < plan.Since)
                {
                    return false.Label($"plan starting {plan.Since:O} charged on a charge that ended {end:O}");
                }
            }
        }
        return true.ToProperty();
    });

    // ------------------------------------------------------------------------------------------------ I5/I6: amounts

    /// <summary>
    /// I6. Each managed line is exactly percent-of-the-snapshot × base, rounded half away from zero to 2 decimals, with the
    /// snapshot's percentage in its text; one line per plan with a positive fee, none for a zero or negative base (credits
    /// only) or a 0 % plan; zero cost; never another plan's percentage.
    /// </summary>
    [Property(MaxTest = 2000)]
    public Property I6_TheFeeIsThePercentOfTheEnrollmentSnapshot() => Prop.ForAll(Scenarios(), s =>
    {
        var bases = OracleBases(s);
        var lines = ManagedServicePlans.BuildStatementLines(s.Plans, s.Charges, "USD");
        var expected = Enumerable.Range(0, s.Plans.Count)
            .Select(i => (Plan: s.Plans[i], Fee: bases[i] <= 0 || s.Plans[i].Percent <= 0
                ? 0m : decimal.Round(bases[i] * s.Plans[i].Percent / 100m, 2, MidpointRounding.AwayFromZero)))
            .Where(x => x.Fee > 0).ToList();
        if (lines.Count != expected.Count)
        {
            return false.Label($"{lines.Count} managed lines, expected {expected.Count}");
        }
        for (var i = 0; i < lines.Count; i++)
        {
            var (plan, fee) = expected[i];
            var l = lines[i];
            if (l.RevenueUsd != fee || l.CostUsd != 0 || l.Category != StatementLineCategory.ManagedService || l.Kind != StatementLineKind.Charge ||
                l.PricingBasis != ManagedServicePlans.BasisManagedPercent ||
                !l.Description.Contains($"· {ManagedServicePlans.PercentText(plan.Percent)}% de ", StringComparison.Ordinal))
            {
                return false.Label($"line {l.Description} {l.RevenueUsd} vs plan {plan.Percent}% fee {fee}");
            }
        }
        return true.ToProperty();
    });

    /// <summary>
    /// I5. The statement's total is the sum of its live lines (charges, managed lines and adjustments), and the managed fees
    /// differ from the exact percentage of their bases by at most half a cent per line (rounding, never accumulated).
    /// </summary>
    [Property(MaxTest = 1000)]
    public Property I5_TheTotalIsTheSumOfTheLines() => Prop.ForAll(Scenarios(), s =>
    {
        var statement = new CustomerStatement { Number = "EC-TEST", Currency = "USD" };
        foreach (var c in s.Charges)
        {
            statement.Lines.Add(c);
        }
        var managed = ManagedServicePlans.BuildStatementLines(s.Plans, s.Charges, "USD");
        foreach (var m in managed)
        {
            statement.Lines.Add(m);
        }
        statement.RecalculateTotals();
        var live = statement.Lines.Where(l => !l.IsDeleted).ToList();
        var bases = OracleBases(s);
        var charged = Enumerable.Range(0, s.Plans.Count).Where(i => bases[i] > 0 && s.Plans[i].Percent > 0).ToList();
        var exact = charged.Sum(i => bases[i] * s.Plans[i].Percent / 100m);
        // Half a cent per plan with a positive base (a fee that rounds to 0.00 adds no line).
        return (statement.RevenueUsd == live.Sum(l => l.RevenueUsd) && statement.CostUsd == live.Sum(l => l.CostUsd) &&
                Math.Abs(managed.Sum(m => m.RevenueUsd) - exact) <= 0.005m * charged.Count)
            .Label($"total {statement.RevenueUsd} vs lines {live.Sum(l => l.RevenueUsd)}; fees {managed.Sum(m => m.RevenueUsd)} vs exact {exact}");
    });

    /// <summary>
    /// I6 (display): the statement prints the percentage rounded half away from zero to 2 decimals; the portal's percentText
    /// must print the same (fast-check found 70.225 shown as 70.22 there; see managedServices.property.test.ts).
    /// </summary>
    [Theory]
    [InlineData("70.225", "70.23")]
    [InlineData("1.005", "1.01")]
    [InlineData("12.5", "12.5")]
    [InlineData("10", "10")]
    [InlineData("15.00", "15")]
    [InlineData("33.3349", "33.33")]
    public void I6_PercentText_RoundsHalfAwayFromZero(string percent, string expected) =>
        Assert.Equal(expected, ManagedServicePlans.PercentText(decimal.Parse(percent, System.Globalization.CultureInfo.InvariantCulture)));

    // ------------------------------------------------------------------------------------------------ enrollment rules

    private static readonly Gen<ManagedPlanEnrollment> Enrollment =
        from status in Gen.Elements(Enum.GetValues<ManagedPlanEnrollmentStatus>())
        from origin in Gen.Elements(Enum.GetValues<ManagedPlanEnrollmentOrigin>())
        from start in Instant
        from days in Gen.Frequency((1, Gen.Constant<int?>(null)), (1, Gen.Choose(0, 300).Select(d => (int?)d)))
        select new ManagedPlanEnrollment
        {
            Status = status,
            Origin = origin,
            StartsAt = start,
            EndsAt = days is { } d ? ManagedPlanEnrollments.EndOfMonth(start.AddDays(d)) : null,
            PercentOfStatement = 15m,
            PercentBase = ManagedServiceLine.Microsoft365,
            ServiceLine = ManagedServiceLine.Microsoft365,
        };

    private static readonly Gen<(DateTimeOffset Start, DateTimeOffset End)> Period =
        from start in Instant
        from days in Gen.Elements(0, 27, 30, 364)
        select (start, start.AddDays(days));

    /// <summary>
    /// I3. With LegacyPurchases = PendingConfirmation (the default), an unconfirmed plan is never charged, in any period; only
    /// Active plans (and, with ChargeFrozenPercent, unconfirmed backfilled ones) are, and only in periods that overlap theirs.
    /// </summary>
    [Property(MaxTest = 3000)]
    public Property I3_PendingConfirmationIsNeverCharged_WhenLegacyPurchasesIsPendingConfirmation() =>
        Prop.ForAll(Arb.From(Enrollment), Arb.From(Period), (e, p) =>
        {
            var charged = e.IsChargedIn(p.Start, p.End, chargeUnconfirmedBackfill: false);
            var expected = e.Status == ManagedPlanEnrollmentStatus.Active && e.StartsAt <= p.End && (e.EndsAt is null || e.EndsAt >= p.Start);
            var withBackfill = e.IsChargedIn(p.Start, p.End, chargeUnconfirmedBackfill: true);
            var expectedWithBackfill = (e.Status == ManagedPlanEnrollmentStatus.Active ||
                                        (e.Status == ManagedPlanEnrollmentStatus.PendingConfirmation && e.Origin == ManagedPlanEnrollmentOrigin.Backfill)) &&
                                       e.StartsAt <= p.End && (e.EndsAt is null || e.EndsAt >= p.Start);
            return (charged == expected && withBackfill == expectedWithBackfill &&
                    !(charged && e.Status == ManagedPlanEnrollmentStatus.PendingConfirmation)).ToProperty();
        });

    /// <summary>
    /// I3. Confirming a pending plan at any instant never makes it chargeable before the month (UTC) of the confirmation: no
    /// statement period that ends before then charges it, and no charge that ended before then enters its base.
    /// </summary>
    [Property(MaxTest = 3000)]
    public Property I3_ConfirmingIsNeverRetroactive() =>
        Prop.ForAll(Arb.From(Enrollment), Arb.From(Instant), Arb.From(Gen.ListOf(Charge, 6)), (e, now, charges) =>
        {
            e.Status = ManagedPlanEnrollmentStatus.PendingConfirmation;
            e.EndsAt = null;
            var before = e.StartsAt;
            ManagedPlanEnrollments.Confirm(e, Guid.NewGuid(), now);
            var monthStart = ManagedPlanEnrollments.StartOfMonth(now);
            var plan = new ActiveManagedPlan(e.CatalogItemId, Guid.Empty, e.PlanName, e.ServiceLine, e.PercentOfStatement, e.PercentBase, e.StartsAt, e.EndsAt);
            var bases = ManagedServicePlans.AttributeBases([plan], charges.ToList())[0];
            return (e.Status == ManagedPlanEnrollmentStatus.Active && e.StartsAt >= monthStart && e.StartsAt >= before && e.ConfirmedAt == now &&
                    !e.IsChargedIn(monthStart.AddYears(-1), monthStart.AddTicks(-1), false) &&
                    bases.All(c => Interval(c).End is not { } end || end >= monthStart)).ToProperty();
        });

    /// <summary>
    /// I2 (D1). Ending an active plan at any instant: with EndOfCurrentMonth it ends at the last second of the current UTC month
    /// (never before now, never in a later month); with ChosenDate the date is refused or ends no earlier than the current
    /// month and the plan's start. After that end the plan is not charged in any later period. An unconfirmed plan ends now.
    /// </summary>
    [Property(MaxTest = 3000)]
    public Property I2_EndingAPlan_StopsItsChargesAfterTheEnd() =>
        Prop.ForAll(Arb.From(Enrollment), Arb.From(Instant), Arb.From(Gen.Choose(-60, 400)), (e, now, chosenOffset) =>
        {
            e.EndsAt = null;
            var chosen = DateOnly.FromDateTime(now.UtcDateTime.AddDays(chosenOffset));
            var monthly = ManagedPlanEnrollments.EndFor(e, new ManagedServicesOptions(), null, now);
            var byDate = ManagedPlanEnrollments.EndFor(e, new ManagedServicesOptions { EndMode = ManagedPlanEndMode.ChosenDate }, chosen, now);
            if (e.Status != ManagedPlanEnrollmentStatus.Active)
            {
                return (monthly.EndsAt == now && byDate.EndsAt == now).ToProperty();
            }
            var ok = monthly.EndsAt == ManagedPlanEnrollments.EndOfMonth(now) && monthly.EndsAt >= now &&
                     monthly.EndsAt!.Value.UtcDateTime.Month == now.UtcDateTime.Month;
            if (byDate.EndsAt is { } end)
            {
                ok &= end >= ManagedPlanEnrollments.StartOfMonth(now) && end >= e.StartsAt && end == ManagedPlanEnrollments.EndOfDay(chosen);
            }
            else
            {
                ok &= byDate.Error is not null;
            }
            foreach (var endsAt in new[] { monthly.EndsAt, byDate.EndsAt }.OfType<DateTimeOffset>())
            {
                e.EndsAt = endsAt;
                ok &= !e.IsChargedIn(endsAt.AddTicks(1), endsAt.AddMonths(1), false);
            }
            return ok.ToProperty();
        });

    /// <summary>
    /// H8 (pinned, not changed): a charge is Azure (base of the Azure plans) when its product is the Azure plan OR its name
    /// contains "Azure". Licenses whose name says Azure (Azure Information Protection, Azure DevOps users) therefore count in
    /// the Azure plan's base and not in the Microsoft 365 plan's, although they are seat licenses on the license invoice.
    /// </summary>
    [Theory]
    [InlineData(BillingCategories.AzurePlanProductId, "Azure plan", StatementLineCategory.AzureConsumption)]
    [InlineData("CFQ7TTC0LH18", "Microsoft 365 Business Basic", StatementLineCategory.License)]
    [InlineData("CFQ7TTC0SYNT", "Azure Information Protection Premium P1", StatementLineCategory.AzureConsumption)]
    [InlineData("CFQ7TTC0SYNT", "Microsoft Entra ID P1", StatementLineCategory.License)]
    public void H8_ClassificationByName_ALicenseNamedAzureCountsAsAzure(string productId, string productName, StatementLineCategory expected) =>
        Assert.Equal(expected, BillingCategories.Classify(productId, productName));
}
