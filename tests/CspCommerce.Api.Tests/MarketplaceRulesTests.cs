using CspCommerce.Api.Domain;
using CspCommerce.Api.Marketplace;

namespace CspCommerce.Api.Tests;

/// <summary>Unit tests for pricing and the order approval state machine.</summary>
public class MarketplaceRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 19, 12, 0, 0, TimeSpan.Zero);

    private static CatalogItem Item(decimal cost = 10m, decimal margin = 20m) =>
        new() { Sku = "M365-BB", Name = "Microsoft 365 Business Basic", CostUsd = cost, DefaultMarginPercent = margin };

    [Theory]
    [InlineData(10, 20, 12.00)]
    [InlineData(6, 15, 6.90)]
    [InlineData(3.333, 0, 3.33)]
    [InlineData(1.005, 0, 1.01)] // midpoint rounds away from zero
    public void UnitPrice_AppliesDefaultMargin(decimal cost, decimal margin, decimal expected) =>
        Assert.Equal(expected, Pricing.UnitPriceUsd(Item(cost, margin), null));

    [Fact]
    public void UnitPrice_CustomerMarginOverridesDefault() =>
        Assert.Equal(11.00m, Pricing.UnitPriceUsd(Item(), new CustomerPrice { MarginPercent = 10m }));

    [Fact]
    public void UnitPrice_FixedPriceWins() =>
        Assert.Equal(9.50m, Pricing.UnitPriceUsd(Item(), new CustomerPrice { MarginPercent = 50m, FixedUnitPriceUsd = 9.5m }));

    [Fact]
    public void Quote_ConvertsToWholePesos()
    {
        var rate = new ExchangeRate { FromCurrency = "USD", ToCurrency = "COP", Rate = 4123.57m, EffectiveDate = new DateOnly(2026, 10, 19), Source = "test" };

        var quote = Pricing.Quote(Item(), null, rate);

        Assert.Equal(12.00m, quote.UnitPriceUsd);
        Assert.Equal(49483m, quote.UnitPriceLocal); // 12 * 4123.57 = 49482.84
        Assert.Equal(new DateOnly(2026, 10, 19), quote.ExchangeRateDate);
    }

    [Fact]
    public void Quote_WithoutRate_IsUsdOnly()
    {
        var quote = Pricing.Quote(Item(), null, null);

        Assert.Equal(12.00m, quote.UnitPriceUsd);
        Assert.Null(quote.LocalCurrency);
        Assert.Null(quote.UnitPriceLocal);
    }

    [Fact]
    public void Quote_KeepsCentsForCurrenciesWithMinorUnits()
    {
        var gtq = new ExchangeRate { FromCurrency = "USD", ToCurrency = "GTQ", Rate = 7.7123m, EffectiveDate = new DateOnly(2026, 10, 19), Source = "test" };

        Assert.Equal(92.55m, Pricing.Quote(Item(), null, gtq).UnitPriceLocal); // 12 * 7.7123 = 92.5476
    }

    private static Order DraftWithLine() =>
        new() { Number = "ORD-1", Lines = [new OrderLine { Quantity = 1 }] };

    [Fact]
    public void UserSubmission_RequiresCustomerThenPartnerApproval()
    {
        var user = Guid.NewGuid();
        var admin = Guid.NewGuid();
        var partner = Guid.NewGuid();
        var order = DraftWithLine();

        order.Submit(user, actorIsCustomerAdmin: false, Now);
        Assert.Equal(OrderStatus.PendingCustomerApproval, order.Status);
        order.ApproveAsCustomer(admin, Now);
        Assert.Equal(OrderStatus.PendingPartnerReview, order.Status);
        order.ApproveAsPartner(partner, Now);

        Assert.Equal(OrderStatus.Approved, order.Status);
        Assert.Equal((user, admin, partner), (order.SubmittedBy!.Value, order.CustomerApprovedBy!.Value, order.PartnerReviewedBy!.Value));
    }

    [Fact]
    public void AdminSubmission_SkipsCustomerApproval()
    {
        var order = DraftWithLine();

        order.Submit(Guid.NewGuid(), actorIsCustomerAdmin: true, Now);

        Assert.Equal(OrderStatus.PendingPartnerReview, order.Status);
    }

    [Fact]
    public void Submitter_CannotApproveOwnOrder()
    {
        var actor = Guid.NewGuid();
        var order = DraftWithLine();
        order.Submit(actor, actorIsCustomerAdmin: false, Now);

        Assert.Throws<OrderWorkflowException>(() => order.ApproveAsCustomer(actor, Now));
    }

    [Fact]
    public void EmptyOrder_CannotBeSubmitted() =>
        Assert.Throws<OrderWorkflowException>(() => new Order { Number = "ORD-2" }.Submit(Guid.NewGuid(), true, Now));

    [Fact]
    public void Reject_RequiresReason_AndCorrectStage()
    {
        var order = DraftWithLine();
        order.Submit(Guid.NewGuid(), actorIsCustomerAdmin: true, Now);

        Assert.Throws<OrderWorkflowException>(() => order.Reject(Guid.NewGuid(), byPartner: true, " ", Now));
        Assert.Throws<OrderWorkflowException>(() => order.Reject(Guid.NewGuid(), byPartner: false, "no budget", Now));
        order.Reject(Guid.NewGuid(), byPartner: true, "  missing tenant consent ", Now);

        Assert.Equal(OrderStatus.Rejected, order.Status);
        Assert.Equal("missing tenant consent", order.RejectionReason);
    }

    [Fact]
    public void ApprovedOrder_CannotBeCancelledOrResubmitted()
    {
        var order = DraftWithLine();
        order.Submit(Guid.NewGuid(), actorIsCustomerAdmin: true, Now);
        order.ApproveAsPartner(Guid.NewGuid(), Now);

        Assert.Throws<OrderWorkflowException>(order.Cancel);
        Assert.Throws<OrderWorkflowException>(() => order.Submit(Guid.NewGuid(), true, Now));
        Assert.Throws<OrderWorkflowException>(order.EnsureEditable);
    }
}
