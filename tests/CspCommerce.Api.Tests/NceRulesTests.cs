using CspCommerce.Api.Domain;
using CspCommerce.Api.PartnerCenter;
using CspCommerce.Api.Provisioning;
using CspCommerce.Api.Tests.Infrastructure;

namespace CspCommerce.Api.Tests;

public class NceRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 20, 12, 0, 0, TimeSpan.Zero);

    private static CatalogItem Item(string? term = "P1Y", string? cycle = "monthly", string? availability = "CFQ7TTC0J1FV") => new()
    {
        Sku = "M365-BB",
        Name = "Business Basic",
        PartnerCenterProductId = "CFQ7TTC0LH18",
        PartnerCenterSkuId = "0001",
        PartnerCenterAvailabilityId = availability,
        TermDuration = term,
        BillingCycle = cycle,
        MinQuantity = 1,
        MaxQuantity = 300,
    };

    private static NceSubscriptionState State(int quantity, DateTimeOffset? cancelUntil = null, string status = "active", bool trial = false, params (int Q, DateTimeOffset Until)[] refundable) =>
        new("sub", status, quantity, trial, cancelUntil, refundable.Select(r => new RefundableDetail(r.Q, r.Until)).ToList());

    [Theory]
    [InlineData("P1M", "monthly", true)]
    [InlineData("P1M", "annual", false)]
    [InlineData("P1Y", "annual", true)]
    [InlineData("P1Y", "monthly", true)]
    [InlineData("P3Y", "triennial", true)]
    [InlineData("P2Y", "monthly", false)]
    public void Purchase_ValidatesTermAndBillingCombination(string term, string cycle, bool allowed) =>
        Assert.Equal(allowed, NceRules.ValidatePurchase(Item(term, cycle), 5).Allowed);

    [Fact]
    public void Purchase_RequiresFullMappingAndQuantityRange()
    {
        Assert.False(NceRules.ValidatePurchase(Item(availability: null), 1).Allowed);
        Assert.False(NceRules.ValidatePurchase(Item(), 0).Allowed);
        Assert.False(NceRules.ValidatePurchase(Item(), 301).Allowed);
    }

    [Fact]
    public void Increase_IsAllowedAnytime_ForActiveNonTrial()
    {
        Assert.True(NceRules.ValidateQuantityChange(State(10), 15, Now).Allowed);
        Assert.False(NceRules.ValidateQuantityChange(State(10, status: "suspended"), 15, Now).Allowed);
        Assert.False(NceRules.ValidateQuantityChange(State(10, trial: true), 15, Now).Allowed);
        Assert.False(NceRules.ValidateQuantityChange(State(10), 10, Now).Allowed);
    }

    [Fact]
    public void Reduction_IsLimitedToRefundableQuantityStillInWindow()
    {
        // 3 licenses added mid-term are refundable until tomorrow; the original 10 expired yesterday.
        var state = State(13, null, "active", false, (10, Now.AddDays(-1)), (3, Now.AddDays(1)));

        Assert.Equal(3, NceRules.ReducibleQuantity(state, Now));
        Assert.True(NceRules.ValidateQuantityChange(state, 10, Now).Allowed);
        var tooMany = NceRules.ValidateQuantityChange(state, 9, Now);
        Assert.False(tooMany.Allowed);
        Assert.Contains("Only 3", tooMany.Reason);
        Assert.False(NceRules.ValidateQuantityChange(state, 0, Now).Allowed);
    }

    [Fact]
    public void Reduction_WindowsCloseTheSafetyMarginEarlier()
    {
        // SUBS-QTY-01: with the portal's 144 h window, each refundable window closes 24 h before Microsoft's.
        var margin = CancellationWindow.Margin(CancellationWindow.DefaultPortal);
        var state = State(13, null, "active", false, (10, Now.AddHours(30)), (3, Now.AddHours(12)));

        Assert.Equal(13, NceRules.ReducibleQuantity(state, Now));
        Assert.Equal(10, NceRules.ReducibleQuantity(state, Now, margin));
        Assert.True(NceRules.ValidateQuantityChange(state, 3, Now, margin).Allowed);
        var denied = NceRules.ValidateQuantityChange(state, 2, Now, margin);
        Assert.False(denied.Allowed);
        Assert.StartsWith(NceRules.QuantityWindowClosedCode, denied.Reason);
        Assert.Contains("144 hours", denied.Reason);
    }

    [Fact]
    public void Cancellation_RequiresOpenWindow()
    {
        Assert.True(NceRules.ValidateCancellation(State(5, Now.AddHours(1)), Now).Allowed);
        Assert.False(NceRules.ValidateCancellation(State(5, Now.AddSeconds(-1)), Now).Allowed);
        Assert.False(NceRules.ValidateCancellation(State(5, null), Now).Allowed);
        Assert.False(NceRules.ValidateCancellation(State(5, Now.AddDays(1), "suspended"), Now).Allowed);
    }

    [Fact]
    public void State_IsParsedFromPartnerCenterResource()
    {
        var resource = FakePartnerCenter.SubscriptionResource("sub-1", 12, Now.AddDays(2), (2, Now.AddDays(3)), (10, Now.AddDays(-5)));

        var state = NceSubscriptionState.FromResource(resource);

        Assert.Equal(("sub-1", "active", 12), (state.Id, state.Status, state.Quantity));
        Assert.Equal(Now.AddDays(2), state.CancellationAllowedUntil);
        Assert.Equal(2, NceRules.ReducibleQuantity(state, Now));
    }

    [Fact]
    public void DerivedRequestIds_AreStableAndDistinct()
    {
        var id = Guid.NewGuid();

        Assert.Equal(ProvisioningService.DeriveRequestId(id, "checkout"), ProvisioningService.DeriveRequestId(id, "checkout"));
        Assert.NotEqual(id.ToString(), ProvisioningService.DeriveRequestId(id, "checkout"));
    }
}
