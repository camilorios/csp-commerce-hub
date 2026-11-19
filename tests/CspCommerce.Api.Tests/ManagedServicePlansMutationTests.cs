using CspCommerce.Api.Billing;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Marketplace;

namespace CspCommerce.Api.Tests;

/// <summary>
/// MANAGED-02: pruebas que faltaban según Stryker.NET (mutantes sobrevivientes en <see cref="ManagedServicePlans"/>).
/// </summary>
public class ManagedServicePlansMutationTests
{
    private static readonly DateTimeOffset Nov1 = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

    private static ActiveManagedPlan Plan(DateTimeOffset since, DateTimeOffset? until = null, decimal percent = 10m) =>
        new(Guid.NewGuid(), Guid.NewGuid(), "Business", ManagedServiceLine.Microsoft365, percent, ManagedServiceLine.Microsoft365, since, until);

    private static StatementLine License(decimal amount, DateTimeOffset start, DateTimeOffset end) => new()
    {
        Kind = StatementLineKind.Charge,
        Category = StatementLineCategory.License,
        Description = "Microsoft 365 E3",
        PricingBasis = "catalog",
        Quantity = 1,
        RevenueUsd = amount,
        ChargeStartDate = start,
        ChargeEndDate = end,
    };

    [Fact]
    public void Covers_PlanEndingAtTheExactInstantTheChargeStarts_StillCoversIt()
    {
        var plan = Plan(Nov1.AddMonths(-1), until: Nov1);
        Assert.True(plan.Covers(Nov1, Nov1.AddMonths(1).AddTicks(-1)));
        Assert.False(plan.Covers(Nov1.AddTicks(1), Nov1.AddMonths(1)));
    }

    [Fact]
    public void Templates_HaveCatalogTextForEveryPlanAndHighlight()
    {
        foreach (var t in ManagedServicePlans.Templates)
        {
            Assert.False(string.IsNullOrWhiteSpace(t.Sku));
            Assert.False(string.IsNullOrWhiteSpace(t.Name));
            Assert.False(string.IsNullOrWhiteSpace(t.BestFor));
            Assert.NotEmpty(t.Highlights);
            Assert.All(t.Highlights, h => Assert.False(string.IsNullOrWhiteSpace(h)));
        }
        Assert.Equal(ManagedServicePlans.Templates.Length, ManagedServicePlans.Templates.Select(t => t.Sku).Distinct().Count());
    }

    [Fact]
    public void StatementLine_DescribesPlanPercentAndBase_AndSpansTheEarliestToLatestBaseCharge()
    {
        var early = License(100m, Nov1, Nov1.AddDays(29));
        var late = License(23.45m, Nov1.AddDays(9), Nov1.AddMonths(1).AddDays(8));

        var line = Assert.Single(ManagedServicePlans.BuildStatementLines([Plan(Nov1.AddMonths(-2))], [late, early], "USD"));

        Assert.Equal("Servicios administrados Microsoft 365 · Plan Business · 10% de 123.45 USD de Microsoft 365", line.Description);
        Assert.Equal(12.35m, line.RevenueUsd);
        Assert.Equal(Nov1, line.ChargeStartDate);
        Assert.Equal(Nov1.AddMonths(1).AddDays(8), line.ChargeEndDate);
    }
    [Fact]
    public void EndFor_ChosenDate_ExplainsAMissingOrTooEarlyDate()
    {
        var options = new ManagedServicesOptions { EndMode = ManagedPlanEndMode.ChosenDate };
        var plan = new ManagedPlanEnrollment { Status = ManagedPlanEnrollmentStatus.Active, StartsAt = Nov1.AddMonths(-3) };
        var now = Nov1.AddDays(9);

        Assert.Equal((null, "Choose the date the plan ends."), ManagedPlanEnrollments.EndFor(plan, options, null, now));
        Assert.Equal((null, "The end date must be in the current month or later, and not before the plan starts."),
            ManagedPlanEnrollments.EndFor(plan, options, new DateOnly(2026, 10, 31), now));
        Assert.Null(ManagedPlanEnrollments.EndFor(plan, options, new DateOnly(2026, 11, 1), now).Error);
    }
}
