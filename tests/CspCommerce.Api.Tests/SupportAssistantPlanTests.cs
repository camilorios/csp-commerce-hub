using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Support;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace CspCommerce.Api.Tests;

/// <summary>
/// SUPPORT-05: the assistant's answers per conversation depend on the customer's plan on the chosen technology (no plan
/// 5, Business 5, Enterprise 15, VIP no limit), the daily and monthly quotas still apply, the chat reports what is left,
/// and the model receives the plan and its activity matrix. The model is a fake: nothing reaches Foundry.
/// </summary>
public sealed class SupportAssistantPlanTests : IDisposable
{
    private static readonly JsonSerializerOptions Json = HttpClientJson.Options;
    private readonly ApiFactory _factory = new();
    private readonly CountingAssistant _assistant = new();

    public void Dispose() => _factory.Dispose();

    private WebApplicationFactory<Program> Host(Dictionary<string, string>? settings = null) => _factory.WithWebHostBuilder(b =>
    {
        foreach (var (key, value) in settings ?? [])
        {
            b.UseSetting(key, value);
        }
        b.ConfigureTestServices(services => services.AddSingleton<ISupportAssistant>(_assistant));
    });

    private static HttpClient As(WebApplicationFactory<Program> host, TestUser user)
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, user.ObjectId.ToString());
        return client;
    }

    private static async Task<SupportChatDto> SendAsync(HttpClient client, Guid org, string text, ManagedServiceLine? technology = null)
    {
        var response = await client.PostAsJsonAsync($"/api/v1/organizations/{org}/support/messages", new SendSupportMessageRequest(text, technology), Json);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<SupportChatDto>(Json))!;
    }

    /// <summary>A managed-services plan bought and delivered live (what MANAGED-01 counts as active).</summary>
    private Task DeliverPlanAsync(Guid orgId, string sku, ManagedServiceLine line) => _factory.WithDbAsync(async db =>
    {
        var item = new CatalogItem
        {
            Sku = sku,
            Name = sku,
            Category = new ProductCategory { Name = "Servicios administrados", Slug = "sa-" + Guid.NewGuid().ToString("N")[..8] },
            Kind = CatalogItemKind.ManagedService,
            BillingCycle = "monthly",
            MinQuantity = 1,
            MaxQuantity = 1,
            IsPublished = true,
            PricingModel = CatalogPricingModel.PercentOfStatement,
            ServiceLine = line,
            PercentOfStatement = 15m,
        };
        db.CatalogItems.Add(item);
        var orderLine = new OrderLine { Kind = OrderLineKind.NewSubscription, CatalogItemId = item.Id, Quantity = 1 };
        orderLine.SnapshotItem(item);
        var order = new Order { OrganizationId = orgId, Number = $"ORD-{Guid.NewGuid():N}"[..20], Status = OrderStatus.Provisioned, Lines = [orderLine] };
        db.Orders.Add(order);
        db.AddActiveEnrollment(orgId, order, orderLine, DateTimeOffset.UtcNow.AddDays(-1));
        db.ProvisioningOperations.Add(new ProvisioningOperation
        {
            OrderId = order.Id,
            OrderLineId = orderLine.Id,
            OrganizationId = orgId,
            Kind = OrderLineKind.NewSubscription,
            Mode = ProvisioningMode.Live,
            Status = ProvisioningStatus.Succeeded,
            CompletedAt = DateTimeOffset.UtcNow.AddDays(-1),
        });
        await db.SaveChangesAsync();
        return true;
    });

    [Fact]
    public async Task WithoutPlan_FiveAnswersPerConversation_ThenTheChatOffersAnAgent_AndANewConversationStartsAgain()
    {
        var user = TestUser.Customer();
        var org = await _factory.SeedOrganizationAsync("Contoso " + Guid.NewGuid(), (user.ObjectId, OrganizationRole.CustomerUser));
        using var host = Host();
        var client = As(host, user);

        var before = await client.GetFromJsonAsync<SupportChatDto>($"/api/v1/organizations/{org.Id}/support/conversation", Json);
        SupportChatDto chat = null!;
        for (var i = 1; i <= 5; i++)
        {
            chat = await SendAsync(client, org.Id, $"Pregunta {i}", ManagedServiceLine.Microsoft365);
        }
        var blocked = await SendAsync(client, org.Id, "Pregunta 6");
        var escalate = await client.PostAsJsonAsync($"/api/v1/organizations/{org.Id}/support/escalate", new EscalateChatRequest(null), Json);

        Assert.Equal((null, 5, 0, 5), (before!.Usage!.Plan, before.Usage.SessionLimit, before.Usage.SessionUsed, before.Usage.Remaining));
        Assert.Equal((5, 0, AssistantLimit.Session), (chat.Usage!.SessionUsed, chat.Usage.Remaining, chat.Usage.LimitReached));
        Assert.Equal(ManagedServiceLine.Microsoft365, chat.Technology);
        Assert.Equal(5, _assistant.Calls.Count);
        Assert.Equal(SupportMessageRole.System, blocked.Messages[^1].Role);
        Assert.Equal(SupportEndpoints.SessionQuotaNotice(5, null), blocked.Messages[^1].Body);
        // At the limit the customer asks for L1, as with "Hablar con un agente".
        Assert.Equal(HttpStatusCode.OK, escalate.StatusCode);
        Assert.Equal(SupportLevel.L1, (await escalate.Content.ReadFromJsonAsync<SupportChatDto>(Json))!.Case!.Level);
    }

    [Fact]
    public async Task TheLimitFollowsThePlanOfTheChosenTechnology_VipHasNone_AndTheDailyQuotaStillApplies()
    {
        var user = TestUser.Customer();
        var org = await _factory.SeedOrganizationAsync("Contoso " + Guid.NewGuid(), (user.ObjectId, OrganizationRole.CustomerUser));
        await DeliverPlanAsync(org.Id, "MS-M365-VIP", ManagedServiceLine.Microsoft365);
        await DeliverPlanAsync(org.Id, "MS-AZURE-ENTERPRISE", ManagedServiceLine.Azure);
        using var host = Host(new() { ["Support:Assistant:DailyAnswersPerUser"] = "8" });
        var client = As(host, user);

        // Before choosing, the higher plan applies: VIP, no session limit; only the daily quota counts.
        var start = await client.GetFromJsonAsync<SupportChatDto>($"/api/v1/organizations/{org.Id}/support/conversation", Json);
        var azure = await SendAsync(client, org.Id, "¿Cómo reviso los costos de mi suscripción?", ManagedServiceLine.Azure);
        // The customer switches to Microsoft 365 in the same conversation: VIP has no session limit.
        var m365 = await SendAsync(client, org.Id, "¿Cómo restablezco la contraseña de un usuario?", ManagedServiceLine.Microsoft365);
        for (var i = 0; i < 6; i++)
        {
            m365 = await SendAsync(client, org.Id, $"Otra {i}");
        }

        Assert.Equal((ManagedPlanTier.VIP, (int?)null, 8), (start!.Usage!.Plan, start.Usage.SessionLimit, start.Usage.Remaining));
        Assert.Equal((ManagedPlanTier.Enterprise, 15, 1, 7), (azure.Usage!.Plan, azure.Usage.SessionLimit, azure.Usage.SessionUsed, azure.Usage.Remaining));
        Assert.Equal((ManagedPlanTier.VIP, (int?)null, 8, 0, AssistantLimit.Daily), (m365.Usage!.Plan, m365.Usage.SessionLimit, m365.Usage.SessionUsed, m365.Usage.Remaining, m365.Usage.LimitReached));
        var afterDaily = await SendAsync(client, org.Id, "Una más");
        Assert.Equal(SupportEndpoints.DailyQuotaNotice, afterDaily.Messages[^1].Body);
        Assert.Equal(8, _assistant.Calls.Count);
    }

    [Fact]
    public async Task TheModelReceivesThePlanAndItsActivities_IncludedWithLevel_OrNotIncluded()
    {
        var user = TestUser.Customer();
        var org = await _factory.SeedOrganizationAsync("Contoso " + Guid.NewGuid(), (user.ObjectId, OrganizationRole.CustomerUser));
        await DeliverPlanAsync(org.Id, "MS-M365-BUSINESS", ManagedServiceLine.Microsoft365);
        using var host = Host();
        var client = As(host, user);

        await SendAsync(client, org.Id, "¿Me crean un buzón compartido?", ManagedServiceLine.Microsoft365);
        await client.PostAsync($"/api/v1/organizations/{org.Id}/support/close", null);
        await SendAsync(client, org.Id, "¿Me revisan una VM?", ManagedServiceLine.Azure);

        var m365 = _assistant.Calls[0].Context.Plan!;
        Assert.Equal((ManagedServiceLine.Microsoft365, ManagedPlanTier.Business, ManagedPlanTier.Business, (ManagedPlanTier?)null), (m365.Line, m365.Tier, m365.Microsoft365, m365.Azure));
        Assert.Equal(105, m365.Activities.Count);
        Assert.Contains("Exchange Online · Crear y revisar buzones compartidos. (requerimiento): no incluida", m365.Activities);
        Assert.Contains("Tareas Generales · Crear cuentas de usuario (requerimiento): incluida, L1", m365.Activities);
        var prompt = m365.ToPrompt();
        Assert.Contains("- Microsoft 365: Business", prompt, StringComparison.Ordinal);
        Assert.Contains("- Microsoft Azure: sin plan", prompt, StringComparison.Ordinal);
        Assert.Contains($"matriz versión {PlanActivities.Current.Version}", prompt, StringComparison.Ordinal);

        var azure = _assistant.Calls[1].Context.Plan!;
        Assert.Equal((ManagedServiceLine.Azure, (ManagedPlanTier?)null), (azure.Line, azure.Tier));
        Assert.Empty(azure.Activities);
        Assert.Contains("Sin plan de Microsoft Azure", azure.ToPrompt(), StringComparison.Ordinal);
        // Customer data stays out: no names, e-mails or tenant in the plan block.
        Assert.DoesNotContain("Contoso", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void Prompt_ExplainsHowToUseThePlan_AndAnUnpublishedMatrixIsNotGuessed()
    {
        Assert.Contains("Plan de soporte del cliente", SupportPrompt.Instructions, StringComparison.Ordinal);
        Assert.Contains("equipo comercial", SupportPrompt.Instructions, StringComparison.Ordinal);
        var unpublished = new AssistantPlanContext(ManagedServiceLine.Azure, ManagedServiceLine.Azure, ManagedPlanTier.VIP, null, ManagedPlanTier.VIP, "v", false, []);
        Assert.Contains("aún no está publicada", unpublished.ToPrompt(), StringComparison.Ordinal);
        Assert.Equal([null, 5, 5, 15], new ManagedPlanTier?[] { ManagedPlanTier.VIP, null, ManagedPlanTier.Business, ManagedPlanTier.Enterprise }
            .Select(t => new SessionAnswerLimits().For(t)));
        Assert.False(new SessionAnswerLimits { Business = -1 }.IsValid);
    }

    private sealed class CountingAssistant : ISupportAssistant
    {
        public List<(AssistantContext Context, IReadOnlyList<AssistantTurn> Conversation)> Calls { get; } = [];

        public bool IsAvailable => true;

        public Task<AssistantReply> ReplyAsync(AssistantContext context, IReadOnlyList<AssistantTurn> conversation, CancellationToken ct)
        {
            lock (Calls)
            {
                Calls.Add((context, conversation));
            }
            return Task.FromResult(new AssistantReply($"Respuesta {Calls.Count}."));
        }
    }
}
