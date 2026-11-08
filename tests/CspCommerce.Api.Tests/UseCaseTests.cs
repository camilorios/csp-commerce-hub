using System.Net;
using System.Net.Http.Json;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Marketplace;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Tests;

/// <summary>Diagnóstico 4.4: use-case recommendations live in the database and match the catalog by identity.</summary>
public sealed class UseCaseTests : IDisposable
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;
    private readonly ApiFactory _factory = new();
    private readonly TestUser _customer = TestUser.Customer();
    private readonly TestUser _operator = TestUser.Operator();

    public void Dispose() => _factory.Dispose();

    private sealed record Seeded(Organization Org, CatalogItem Annual, CatalogItem Monthly, CatalogItem Restricted);

    private async Task<Seeded> SeedAsync()
    {
        var org = await _factory.SeedOrganizationAsync("Contoso " + Guid.NewGuid(), (_customer.ObjectId, OrganizationRole.CustomerAdmin));
        return await _factory.WithDbAsync(async db =>
        {
            var category = new ProductCategory { Name = "Microsoft 365", Slug = "m365-" + Guid.NewGuid().ToString("N")[..8] };
            CatalogItem Item(string sku, string name, string term, bool all = true, string pcSku = "0002") => new()
            {
                Sku = sku,
                Name = name,
                Category = category,
                Kind = CatalogItemKind.Microsoft365License,
                TermDuration = term,
                BillingCycle = "monthly",
                CostUsd = 20m,
                DefaultMarginPercent = 10m,
                IsPublished = true,
                PublishToAllCustomers = all,
                PartnerCenterProductId = "CFQ7TTC0LCHC",
                PartnerCenterSkuId = pcSku,
            };
            var monthly = Item("BP-M", "Microsoft 365 Business Premium (mensual)", "P1M");
            var annual = Item("BP-Y", "Microsoft 365 Business Premium", "P1Y");
            // Same SKU but only for another customer: never offered to this one.
            var restricted = Item("BP-X", "Microsoft 365 Business Premium (otro cliente)", "P3Y", all: false);
            db.CatalogItems.AddRange(monthly, annual, restricted);
            await db.SaveChangesAsync();
            Assert.Equal(10, await UseCaseSeed.SeedIfEmptyAsync(db, default));
            Assert.Equal(0, await UseCaseSeed.SeedIfEmptyAsync(db, default));
            return new Seeded(org, annual, monthly, restricted);
        });
    }

    private Task<List<UseCaseDto>?> ListAsync(Guid orgId) =>
        _factory.CreateClientAs(_customer).GetFromJsonAsync<List<UseCaseDto>>($"/api/v1/marketplace/use-cases?organizationId={orgId}", Json);

    [Fact]
    public async Task Seed_LinksByIdentity_AndRenamingTheCatalogItemKeepsTheMatch()
    {
        var seed = await SeedAsync();

        var linked = await _factory.WithDbAsync(db => db.UseCaseItems.Where(i => i.LicenseName == "Microsoft 365 Business Premium").ToListAsync());
        Assert.All(linked, i => Assert.Equal((seed.Annual.Id, "CFQ7TTC0LCHC", "0002"), (i.CatalogItemId!.Value, i.PartnerCenterProductId, i.PartnerCenterSkuId)));

        await _factory.WithDbAsync(async db =>
        {
            (await db.CatalogItems.SingleAsync(i => i.Id == seed.Annual.Id)).Name = "Business Premium (renombrado)";
            (await db.CatalogItems.SingleAsync(i => i.Id == seed.Monthly.Id)).Name = "Otro nombre";
            return await db.SaveChangesAsync();
        });

        var devices = (await ListAsync(seed.Org.Id))!.Single(u => u.Slug == "device-management");
        var smb = devices.Tiers.Single(t => t.MaxUsers == 300);
        var bp = Assert.Single(smb.Base);
        // Exact catalog item first, then the other variants of the same Partner Center SKU; never the restricted one.
        Assert.Equal([seed.Annual.Id, seed.Monthly.Id], bp.CatalogItemIds);
        Assert.Equal("Microsoft 365 Business Premium", bp.LicenseName);
        Assert.Equal(10, (await ListAsync(seed.Org.Id))!.Count);
        // Items with no catalog link match nothing (no fallback to names).
        Assert.Empty(devices.Tiers.Single(t => t.MinUsers == 301).Base.SelectMany(b => b.CatalogItemIds));
    }

    [Fact]
    public async Task OnlyMembers_SeeTheRecommendations_AndOnlyPublishedOnes()
    {
        var seed = await SeedAsync();
        var outsider = await _factory.CreateClientAs(TestUser.Customer()).GetAsync($"/api/v1/marketplace/use-cases?organizationId={seed.Org.Id}");
        Assert.Equal(HttpStatusCode.NotFound, outsider.StatusCode);

        await _factory.WithDbAsync(async db =>
        {
            (await db.UseCases.SingleAsync(u => u.Slug == "analytics")).IsPublished = false;
            return await db.SaveChangesAsync();
        });
        Assert.DoesNotContain((await ListAsync(seed.Org.Id))!, u => u.Slug == "analytics");
    }

    private static UpsertUseCaseRequest Request(string slug, Guid? catalogItemId = null, Guid? stamp = null, string title = "Respaldo de datos") => new(
        slug, title, "Copias de seguridad de correo y archivos.", ["Restauración en minutos"], "Configuración del respaldo.", 50, true,
        [new UpsertUseCaseTier(1, null, "Cualquier tamaño", [
            new UpsertUseCaseItem(UseCaseItemRole.Base, "Microsoft 365 Business Premium", "Licencia base.", catalogItemId),
            new UpsertUseCaseItem(UseCaseItemRole.AddOn, "Microsoft 365 Backup", "Respaldo.", null, "CFQ7TTC0XXXX", "0001"),
        ])], stamp);

    [Fact]
    public async Task Partner_ManagesUseCases_WithValidationConcurrencyAndAudit()
    {
        var seed = await SeedAsync();
        var op = _factory.CreateClientAs(_operator);

        Assert.Equal(HttpStatusCode.Forbidden, (await _factory.CreateClientAs(_customer).PostAsJsonAsync("/api/v1/marketplace/admin/use-cases", Request("backup"), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _factory.CreateClientAs(TestUser.Finance()).PostAsJsonAsync("/api/v1/marketplace/admin/use-cases", Request("backup"), Json)).StatusCode);
        var noBase = Request("backup") with { Tiers = [new UpsertUseCaseTier(1, null, "Todos", [new UpsertUseCaseItem(UseCaseItemRole.AddOn, "Solo complemento", "x")])] };
        Assert.Equal(HttpStatusCode.BadRequest, (await op.PostAsJsonAsync("/api/v1/marketplace/admin/use-cases", noBase, Json)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await op.PostAsJsonAsync("/api/v1/marketplace/admin/use-cases", Request("Mal Slug"), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await op.PostAsJsonAsync("/api/v1/marketplace/admin/use-cases", Request("backup", Guid.NewGuid()), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await op.PostAsJsonAsync("/api/v1/marketplace/admin/use-cases", Request("copilot"), Json)).StatusCode);

        var created = await op.PostAsJsonAsync("/api/v1/marketplace/admin/use-cases", Request("backup", seed.Annual.Id), Json);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var dto = (await created.Content.ReadFromJsonAsync<UseCaseAdminDto>(Json))!;
        Assert.Equal([1, 0], dto.Tiers[0].Items.Select(i => i.MatchCount));
        Assert.Equal("Microsoft 365 Business Premium", dto.Tiers[0].Items[0].CatalogItemName);

        var stale = await op.PutAsJsonAsync($"/api/v1/marketplace/admin/use-cases/{dto.Id}", Request("backup", stamp: Guid.NewGuid()), Json);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var updated = await op.PutAsJsonAsync($"/api/v1/marketplace/admin/use-cases/{dto.Id}", Request("backup", seed.Monthly.Id, dto.ConcurrencyStamp, "Respaldo en la nube"), Json);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var after = (await updated.Content.ReadFromJsonAsync<UseCaseAdminDto>(Json))!;
        Assert.Equal("Respaldo en la nube", after.Title);
        Assert.NotEqual(dto.ConcurrencyStamp, after.ConcurrencyStamp);
        Assert.Equal(seed.Monthly.Id, after.Tiers.Single().Items[0].CatalogItemId);

        var customerView = (await ListAsync(seed.Org.Id))!.Single(u => u.Slug == "backup");
        Assert.Equal(seed.Monthly.Id, customerView.Tiers.Single().Base.Single().CatalogItemIds[0]);
        Assert.Empty(customerView.Tiers.Single().AddOns.Single().CatalogItemIds);

        var audits = await _factory.WithDbAsync(db => db.AuditEntries.Where(a => a.EntityId == dto.Id).Select(a => new { a.Action, a.ActorObjectId }).ToListAsync());
        Assert.Contains(audits, a => a.Action == "Updated" && a.ActorObjectId == _operator.ObjectId);

        Assert.Equal(HttpStatusCode.NoContent, (await op.DeleteAsync($"/api/v1/marketplace/admin/use-cases/{dto.Id}")).StatusCode);
        Assert.DoesNotContain((await ListAsync(seed.Org.Id))!, u => u.Slug == "backup");
        var admin = await op.GetFromJsonAsync<List<UseCaseAdminDto>>("/api/v1/marketplace/admin/use-cases", Json);
        Assert.Equal(10, admin!.Count);
    }

    [Fact]
    public async Task LinkByName_ReportsWhatItCouldNotResolve()
    {
        await SeedAsync();
        var result = await (await _factory.CreateClientAs(_operator).PostAsync("/api/v1/marketplace/admin/use-cases/link-by-name", null))
            .Content.ReadFromJsonAsync<UseCaseLinkResult>(Json);

        Assert.Equal(0, result!.Linked);
        Assert.Contains("Microsoft 365 E3", result.Unresolved);
        Assert.DoesNotContain("Microsoft 365 Business Premium", result.Unresolved);
    }

    [Fact]
    public void BestByName_PrefersAnnualMonthly_AndAvoidsNoTeamsVariants()
    {
        CatalogItem Item(string name, string term) => new() { Sku = name, Name = name, TermDuration = term, BillingCycle = "monthly", CostUsd = 1m };
        var items = new[] { Item("Microsoft 365 E3 (mensual)", "P1M"), Item("Microsoft 365 E3 (no Teams)", "P1Y"), Item("Microsoft 365 E3", "P1Y") };
        Assert.Equal("Microsoft 365 E3", UseCaseSeed.BestByName(items, "Microsoft 365 E3")!.Name);
        Assert.Equal("Microsoft 365 E3 (no Teams)", UseCaseSeed.BestByName(items, "Microsoft 365 E3 (no Teams)")!.Name);
        Assert.Null(UseCaseSeed.BestByName(items, "Microsoft Intune Suite"));
    }
}
