using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Marketplace;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Tests;

public sealed class PriceListTests : IDisposable
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;
    private readonly ApiFactory _factory = new();
    private readonly TestUser _operator = TestUser.Operator();

    public void Dispose() => _factory.Dispose();

    // Synthetic rows in the NCE license-based layout; values are illustrative, not real price-list data.
    private const string Csv =
        "﻿\"ProductTitle\",\"ProductId\",\"SkuId\",\"SkuTitle\",\"Publisher\",\"SkuDescription\",\"UnitOfMeasure\",\"TermDuration\",\"BillingPlan\",\"Market\",\"Currency\",\"UnitPrice\",\"PricingTierRangeMin\",\"PricingTierRangeMax\",\"EffectiveStartDate\",\"EffectiveEndDate\",\"Tags\",\"ERP Price\",\"Segment\"\r\n" +
        "\"Microsoft 365 Business Basic\",\"CFQ7TTC0LH18\",\"0001\",\"Microsoft 365 Business Basic\",\"Microsoft Corporation\",\"Email, \"\"Teams\"\" and files\",\"\",\"P1Y\",\"Monthly\",\"GT\",\"USD\",\"5.04\",\"\",\"\",\"1/1/2024 12:00:00 AM\",\"\",\"License\",\"6.30\",\"Commercial\"\r\n" +
        "\"Microsoft 365 Business Basic\",\"CFQ7TTC0LH18\",\"0001\",\"Microsoft 365 Business Basic\",\"Microsoft Corporation\",\"\",\"\",\"P1M\",\"Monthly\",\"GT\",\"USD\",\"6.05\",\"\",\"\",\"1/1/2024 12:00:00 AM\",\"\",\"License\",\"7.56\",\"Commercial\"\r\n" +
        "\"Microsoft 365 Business Basic\",\"CFQ7TTC0LH18\",\"0001\",\"Microsoft 365 Business Basic\",\"Microsoft Corporation\",\"\",\"\",\"P1Y\",\"Monthly\",\"GT\",\"USD\",\"9.99\",\"\",\"\",\"1/1/2020 12:00:00 AM\",\"1/1/2021 12:00:00 AM\",\"License\",\"9.99\",\"Commercial\"\r\n" +
        "\"Contoso Niche Add-on\",\"CFQ7TTC0ZZZZ\",\"0002\",\"Contoso Niche Add-on\",\"Microsoft Corporation\",\"\",\"\",\"P1Y\",\"Annual\",\"GT\",\"USD\",\"120\",\"\",\"\",\"1/1/2024 12:00:00 AM\",\"\",\"License\",\"150\",\"Commercial\"\r\n" +
        "\"Microsoft 365 Business Basic\",\"CFQ7TTC0LH18\",\"0001\",\"Microsoft 365 Business Basic\",\"Microsoft Corporation\",\"\",\"\",\"P1Y\",\"Monthly\",\"GT\",\"USD\",\"4.00\",\"300\",\"\",\"1/1/2024 12:00:00 AM\",\"\",\"License\",\"5.00\",\"Commercial\"\r\n" +
        "\"Azure thing\",\"DZH318Z0BQ3Q\",\"0001\",\"Azure thing\",\"Microsoft Corporation\",\"\",\"\",\"\",\"OneTime\",\"GT\",\"USD\",\"1\",\"\",\"\",\"1/1/2024 12:00:00 AM\",\"\",\"\",\"\",\"Commercial\"\r\n";

    [Fact]
    public async Task Parser_KeepsCurrentBaseTierRows_FromCsvOrZip()
    {
        var plain = await PriceListEndpoints.ParseAsync(new MemoryStream(Encoding.UTF8.GetBytes(Csv)), DateTimeOffset.UtcNow, default);

        var zipped = new MemoryStream();
        using (var zip = new ZipArchive(zipped, ZipArchiveMode.Create, leaveOpen: true))
        {
            await using var w = new StreamWriter(zip.CreateEntry("sheets.csv").Open());
            await w.WriteAsync(Csv);
        }
        zipped.Position = 0;
        var fromZip = await PriceListEndpoints.ParseAsync(zipped, DateTimeOffset.UtcNow, default);

        Assert.Equal(3, plain.Count);
        Assert.Equal(3, fromZip.Count);
        var annual = plain.Single(e => e.ProductId == "CFQ7TTC0LH18" && e.TermDuration == "P1Y");
        Assert.Equal((5.04m, 6.30m, "monthly", "GT"), (annual.UnitPrice, annual.ErpPrice, annual.BillingCycle, annual.Market));
        Assert.Equal("annual", plain.Single(e => e.ProductId == "CFQ7TTC0ZZZZ").BillingCycle);
        await Assert.ThrowsAsync<FormatException>(() => PriceListEndpoints.ParseAsync(new MemoryStream("a,b\n1,2"u8.ToArray()), DateTimeOffset.UtcNow, default));
    }

    private async Task<HttpResponseMessage> UploadAsync(TestUser who, string csv)
    {
        var content = new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes(csv)), "file", "pricelist.csv" } };
        return await _factory.CreateClientAs(who).PostAsync("/api/v1/marketplace/admin/price-list", content);
    }

    [Fact]
    public async Task Upload_RecommendsTopLicenses_AndRepricesMappedItems()
    {
        var item = await _factory.WithDbAsync(async db =>
        {
            var category = new ProductCategory { Name = "Business", Slug = "business" };
            var i = new CatalogItem
            {
                Sku = "BB-Y",
                Name = "Business Basic",
                Category = category,
                TermDuration = "P1Y",
                BillingCycle = "monthly",
                CostUsd = 1m,
                PartnerCenterProductId = "CFQ7TTC0LH18",
                PartnerCenterSkuId = "0001",
                PartnerCenterAvailabilityId = "AV1",
            };
            db.CatalogItems.Add(i);
            await db.SaveChangesAsync();
            return i;
        });

        var byFinance = await UploadAsync(TestUser.Finance(), Csv);
        var upload = await UploadAsync(_operator, Csv);
        var summary = await upload.Content.ReadFromJsonAsync<PriceListSummaryDto>(Json);
        var reupload = await UploadAsync(_operator, Csv);
        var op = _factory.CreateClientAs(_operator);
        var recommended = await op.GetFromJsonAsync<List<PriceListOfferDto>>("/api/v1/marketplace/admin/price-list/offers", Json);
        var searched = await op.GetFromJsonAsync<List<PriceListOfferDto>>("/api/v1/marketplace/admin/price-list/offers?search=niche", Json);
        var applied = await (await op.PostAsync("/api/v1/marketplace/admin/price-list/apply-costs", null)).Content.ReadFromJsonAsync<ApplyCostsResultDto>(Json);
        var cost = await _factory.WithDbAsync(db => db.CatalogItems.Where(i => i.Id == item.Id).Select(i => i.CostUsd).SingleAsync());
        var euro = await UploadAsync(_operator, Csv.Replace("\"USD\"", "\"EUR\""));

        Assert.Equal(HttpStatusCode.Forbidden, byFinance.StatusCode);
        Assert.Equal(HttpStatusCode.OK, upload.StatusCode);
        Assert.Equal(("GT", 3), (summary!.Market, summary.Rows));
        Assert.Equal(HttpStatusCode.OK, reupload.StatusCode);
        Assert.Equal(3, await _factory.WithDbAsync(db => db.PriceListEntries.CountAsync()));
        Assert.Equal(2, recommended!.Count);
        Assert.All(recommended, o => Assert.Equal(("business", false, true), (o.SuggestedCategorySlug, o.IsAddOn, o.IsRecommended)));
        Assert.Equal(item.Id, recommended.Single(o => o.TermDuration == "P1Y").CatalogItemId);
        Assert.Null(recommended.Single(o => o.TermDuration == "P1M").CatalogItemId);
        Assert.Equal(("Contoso Niche Add-on", false, 120m), (searched!.Single().SkuTitle, searched.Single().IsRecommended, searched.Single().CostUsd));
        Assert.Equal(new ApplyCostsResultDto(1, 0, 0), applied);
        Assert.Equal(5.04m, cost);
        Assert.Equal(HttpStatusCode.BadRequest, euro.StatusCode);
    }
}
