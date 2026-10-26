using System.Text;
using CspCommerce.Api.Billing;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Marketplace;

namespace CspCommerce.Api.Tests;

/// <summary>Regression tests for the independent (Codex) review findings fixed in block 1.</summary>
public sealed class CodexReviewFixesTests
{
    private static CatalogItem Item(string sku, string term, string cycle, string availability) => new()
    {
        Sku = sku,
        Name = sku,
        TermDuration = term,
        BillingCycle = cycle,
        PartnerCenterProductId = "CFQ7TTC0LH18",
        PartnerCenterSkuId = "0001",
        PartnerCenterAvailabilityId = availability,
    };

    [Fact]
    public void H02_ChargesResolveToTheExactOffer_NotTheFirstItemOfTheSku()
    {
        var monthly = Item("BB-M", "P1M", "monthly", "AV-M");
        var annual = Item("BB-Y", "P1Y", "annual", "AV-Y");
        IReadOnlyList<CatalogItem> both = [monthly, annual];

        Assert.Same(annual, Rebilling.ResolveItem(both, "AV-Y", null, null));
        Assert.Same(annual, Rebilling.ResolveItem(both, null, "P1Y", "annual"));
        Assert.Same(monthly, Rebilling.ResolveItem(both, "unknown", "P1M", "monthly"));
        Assert.Null(Rebilling.ResolveItem(both, null, null, null)); // ambiguous: fallback margin, never a guess
        Assert.Same(monthly, Rebilling.ResolveItem([monthly], null, null, null));
        Assert.Equal(("P1Y", "monthly"), Rebilling.ParseTermAndBilling("One-Year commitment for monthly billing"));
        Assert.Equal(("P1M", "monthly"), Rebilling.ParseTermAndBilling("One-Month commitment for monthly billing"));
        Assert.Equal(("P3Y", "annual"), Rebilling.ParseTermAndBilling("Three-Year commitment for yearly billing"));
        Assert.Equal((null, null), Rebilling.ParseTermAndBilling(null));
    }

    [Fact]
    public void H11_ApplicationRoleGrants_AreDmlOnly_AndRejectInjectedNames()
    {
        var sql = CspCommerce.Api.Persistence.DatabaseServiceCollectionExtensions.ApplicationRoleGrants("id-cspch-dev-api");

        Assert.Contains(sql, s => s.Contains("pgaadauth_create_principal('id-cspch-dev-api', false, false)"));
        Assert.Contains(sql, s => s == "GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO \"id-cspch-dev-api\";");
        Assert.DoesNotContain(sql, s => s.Contains("ALL PRIVILEGES") || s.Contains("CREATE ON") || s.Contains("GRANT azure_pg_admin"));
        Assert.Contains(sql, s => s.Contains("REVOKE azure_pg_admin FROM \"id-cspch-dev-api\""));
        Assert.Throws<ArgumentException>(() => CspCommerce.Api.Persistence.DatabaseServiceCollectionExtensions.ApplicationRoleGrants("x\"; DROP TABLE orders; --"));
    }

    private static readonly string Header =
        "ProductTitle,ProductId,SkuId,SkuTitle,TermDuration,BillingPlan,Market,Currency,UnitPrice\n";

    [Fact]
    public async Task H06_PriceListParser_RejectsOversizedFieldsAndRows()
    {
        var longField = Header + "\"" + new string('x', PriceListEndpoints.MaxFieldChars + 10) + "\",P,0001,S,P1Y,Monthly,GT,USD,1\n";
        var wide = Header + string.Join(",", Enumerable.Repeat("a", PriceListEndpoints.MaxFields + 5)) + "\n";

        await Assert.ThrowsAsync<FormatException>(() => PriceListEndpoints.ParseAsync(new MemoryStream(Encoding.UTF8.GetBytes(longField)), DateTimeOffset.UtcNow, default));
        await Assert.ThrowsAsync<FormatException>(() => PriceListEndpoints.ParseAsync(new MemoryStream(Encoding.UTF8.GetBytes(wide)), DateTimeOffset.UtcNow, default));
        var ok = await PriceListEndpoints.ParseAsync(new MemoryStream(Encoding.UTF8.GetBytes(Header + "T,P,0001,S,P1Y,Monthly,GT,USD,1\n")), DateTimeOffset.UtcNow, default);
        Assert.Single(ok);
    }
}
