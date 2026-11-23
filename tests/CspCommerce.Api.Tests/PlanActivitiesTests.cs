using System.Net;
using System.Net.Http.Json;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Marketplace;
using CspCommerce.Api.Support;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Tests;

/// <summary>PLANS-CAT-01: the support activities matrix as versioned data, and the customer's plan per service line.</summary>
public sealed class PlanActivitiesTests : IDisposable
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;
    private readonly ApiFactory _factory = new();
    private readonly TestUser _admin = TestUser.Customer();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public void Matrix_LoadsTheMicrosoft365Activities_WithLevelsForEveryPlan_AndAnEmptyAzureSlot()
    {
        var matrix = PlanActivities.Current;
        Assert.False(string.IsNullOrWhiteSpace(matrix.Version));
        Assert.Equal([ManagedPlanTier.Business, ManagedPlanTier.Enterprise, ManagedPlanTier.VIP], matrix.Plans);
        var m365 = PlanActivities.For(ManagedServiceLine.Microsoft365);
        Assert.Equal(103, m365.Count);
        Assert.Empty(PlanActivities.For(ManagedServiceLine.Azure));
        // PLANS-M365-02: the totals of the Millicom deck, per plan and level.
        static Dictionary<int, int> ByLevel(IEnumerable<PlanActivityDto> list, ManagedPlanTier tier) =>
            list.Where(a => a.Levels[tier] > 0).GroupBy(a => a.Levels[tier]).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(new Dictionary<int, int> { [1] = 30 }, ByLevel(m365, ManagedPlanTier.Business));
        Assert.Equal(new Dictionary<int, int> { [1] = 37, [2] = 24 }, ByLevel(m365, ManagedPlanTier.Enterprise));
        Assert.Equal(new Dictionary<int, int> { [1] = 35, [2] = 26, [3] = 42 }, ByLevel(m365, ManagedPlanTier.VIP));
        Assert.Equal(9, m365.Count(a => a.Type == PlanActivityType.Incident));
        Assert.All(m365, a => Assert.All(matrix.Plans, p => Assert.InRange(a.Levels[p], 0, 3)));
        Assert.Equal(m365.Count, m365.Select(a => a.Id).Distinct().Count());
        // A higher plan never attends less than a lower one.
        Assert.All(m365, a => Assert.True(
            (a.Levels[ManagedPlanTier.Business] == 0 || a.Levels[ManagedPlanTier.Enterprise] > 0) &&
            (a.Levels[ManagedPlanTier.Enterprise] == 0 || a.Levels[ManagedPlanTier.VIP] > 0), a.Name));
        Assert.Contains(m365, a => a.Name == "Redirección a comercial si no tiene plan de soporte");
        Assert.Contains(m365, a => a.Type == PlanActivityType.Incident && a.Name == "Falla de acceso a cuentas" && a.Levels[ManagedPlanTier.VIP] == 2);
    }

    [Fact]
    public void Matrix_DeclaresTheMicrosoft365AreasInDeckOrder_WithTheirAdminCenter()
    {
        var line = PlanActivities.Current.ServiceLines.Single(l => l.ServiceLine == ManagedServiceLine.Microsoft365);
        Assert.Equal(
            ["CSP", "Tareas generales", "Tenant Microsoft 365", "Microsoft Entra ID", "Exchange Online", "Microsoft Teams", "SharePoint Online",
             "Microsoft OneDrive", "Microsoft Defender para Microsoft 365", "Microsoft Purview y DLP", "Escalamiento a Microsoft"],
            line.Areas!.Select(a => a.Name));
        Assert.Equal(line.Areas!.Select(a => a.Name), line.Activities.Select(a => a.Area).Distinct());
        Assert.Equal("Centro de administración de Exchange", line.Areas!.Single(a => a.Name == "Exchange Online").AdminCenter);
        Assert.All(line.Areas!, a => Assert.False(string.IsNullOrWhiteSpace(a.AdminCenter)));
        Assert.Null(PlanActivities.Current.ServiceLines.Single(l => l.ServiceLine == ManagedServiceLine.Azure).Areas);
    }

    [Theory]
    [InlineData("Microsft")]
    [InlineData("Microsoft365")]
    [InlineData("Desbloque ")]
    [InlineData("restrigidas")]
    [InlineData("Orientacion")]
    [InlineData("..")]
    public void Matrix_HasTheTyposOfTheSourceFixed(string typo) =>
        Assert.DoesNotContain(PlanActivities.For(ManagedServiceLine.Microsoft365), a => a.Name.Contains(typo, StringComparison.Ordinal));

    [Fact]
    public void Validate_RejectsUnknownLevelsMissingPlansAndDuplicatedIds()
    {
        static PlanActivitiesDto With(params PlanActivityDto[] activities) =>
            new("t", "t", [ManagedPlanTier.Business, ManagedPlanTier.Enterprise, ManagedPlanTier.VIP], [new(ManagedServiceLine.Microsoft365, [.. activities])]);
        var ok = new Dictionary<ManagedPlanTier, int> { [ManagedPlanTier.Business] = 1, [ManagedPlanTier.Enterprise] = 1, [ManagedPlanTier.VIP] = 1 };
        PlanActivities.Validate(With(new PlanActivityDto("a", "Área", PlanActivityType.Request, "Uno", ok)));
        Assert.Throws<InvalidOperationException>(() => PlanActivities.Validate(With(new PlanActivityDto("a", "Área", PlanActivityType.Request, "Uno", ok), new PlanActivityDto("a", "Área", PlanActivityType.Request, "Dos", ok))));
        Assert.Throws<InvalidOperationException>(() => PlanActivities.Validate(With(new PlanActivityDto("a", "Área", PlanActivityType.Request, "Uno", new() { [ManagedPlanTier.Business] = 1 }))));
        Assert.Throws<InvalidOperationException>(() => PlanActivities.Validate(With(new PlanActivityDto("a", "Área", PlanActivityType.Request, "Uno", new(ok) { [ManagedPlanTier.VIP] = 4 }))));
    }

    [Fact]
    public void Validate_RejectsDuplicatedAreasAndActivitiesOutsideTheDeclaredAreas()
    {
        var ok = new Dictionary<ManagedPlanTier, int> { [ManagedPlanTier.Business] = 1, [ManagedPlanTier.Enterprise] = 1, [ManagedPlanTier.VIP] = 1 };
        static PlanActivitiesDto With(List<PlanAreaDto> areas, PlanActivityDto activity) =>
            new("t", "t", [ManagedPlanTier.Business, ManagedPlanTier.Enterprise, ManagedPlanTier.VIP], [new(ManagedServiceLine.Microsoft365, [activity], areas)]);
        var activity = new PlanActivityDto("a", "Área", PlanActivityType.Request, "Uno", ok);
        PlanActivities.Validate(With([new("Área", "Centro")], activity));
        PlanActivities.Validate(With([new("Área", null)], activity));
        Assert.Throws<InvalidOperationException>(() => PlanActivities.Validate(With([new("Área", "x"), new("Área", "y")], activity)));
        Assert.Throws<InvalidOperationException>(() => PlanActivities.Validate(With([new("Otra", "x")], activity)));
    }

    [Theory]
    [InlineData("MS-M365-VIP", ManagedPlanTier.VIP)]
    [InlineData("MS-AZURE-ENTERPRISE", ManagedPlanTier.Enterprise)]
    [InlineData(" business ", ManagedPlanTier.Business)]
    [InlineData("Enterprise VIP", ManagedPlanTier.VIP)]
    [InlineData("Premium", null)]
    [InlineData("", null)]
    public void ParseTier_ReadsTheLevelFromSkuOrName(string value, ManagedPlanTier? expected) =>
        Assert.Equal(expected, PlanActivities.ParseTier(value));

    [Fact]
    public async Task Endpoints_ServeTheMatrix_AndTheCustomersPlanPerLine_OnlyForMembers()
    {
        var org = await _factory.SeedOrganizationAsync("Contoso " + Guid.NewGuid(), (_admin.ObjectId, OrganizationRole.CustomerAdmin));
        var other = await _factory.SeedOrganizationAsync("Fabrikam " + Guid.NewGuid());
        await _factory.WithDbAsync(async db =>
        {
            var item = new CatalogItem
            {
                Sku = "MS-M365-ENTERPRISE",
                Name = "Plan a la medida",
                Category = new ProductCategory { Name = "Servicios administrados", Slug = "sa-" + Guid.NewGuid().ToString("N")[..8] },
                Kind = CatalogItemKind.ManagedService,
                BillingCycle = "monthly",
                MinQuantity = 1,
                MaxQuantity = 1,
                IsPublished = true,
                PricingModel = CatalogPricingModel.PercentOfStatement,
                ServiceLine = ManagedServiceLine.Microsoft365,
                PercentOfStatement = 15m,
            };
            db.CatalogItems.Add(item);
            var line = new OrderLine { Kind = OrderLineKind.NewSubscription, CatalogItemId = item.Id, Quantity = 1 };
            line.SnapshotItem(item);
            var order = new Order { OrganizationId = org.Id, Number = $"ORD-{Guid.NewGuid():N}"[..20], Status = OrderStatus.Provisioned, Lines = [line] };
            db.Orders.Add(order);
            db.AddActiveEnrollment(org.Id, order, line, DateTimeOffset.UtcNow.AddDays(-3));
            db.ProvisioningOperations.Add(new ProvisioningOperation
            {
                OrderId = order.Id,
                OrderLineId = line.Id,
                OrganizationId = org.Id,
                Kind = OrderLineKind.NewSubscription,
                Mode = ProvisioningMode.Live,
                Status = ProvisioningStatus.Succeeded,
                CompletedAt = DateTimeOffset.UtcNow.AddDays(-3),
            });
            await db.SaveChangesAsync();
            return true;
        });

        var client = _factory.CreateClientAs(_admin);
        var matrix = await client.GetFromJsonAsync<PlanActivitiesDto>("/api/v1/plan-activities", Json);
        Assert.Equal(103, matrix!.ServiceLines.Single(l => l.ServiceLine == ManagedServiceLine.Microsoft365).Activities.Count);

        var plan = await client.GetFromJsonAsync<CustomerPlanDto>($"/api/v1/organizations/{org.Id}/plan", Json);
        var m365 = plan!.Lines.Single(l => l.ServiceLine == ManagedServiceLine.Microsoft365);
        // The SKU is the stable key: a renamed plan keeps its level.
        Assert.Equal(ManagedPlanTier.Enterprise, m365.Tier);
        Assert.Equal("Plan a la medida", m365.PlanName);
        Assert.Null(plan.Lines.Single(l => l.ServiceLine == ManagedServiceLine.Azure).Tier);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/organizations/{other.Id}/plan")).StatusCode);
    }
}
