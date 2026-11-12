using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Support;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CspCommerce.Api.Tests;

/// <summary>SUPPORT-01: chat with the assistant, L1 cases in the console and escalation to the ITSM tool.</summary>
public sealed class SupportChatTests : IDisposable
{
    private static readonly JsonSerializerOptions Json = HttpClientJson.Options;
    private readonly ApiFactory _factory = new();
    private readonly FakeAssistant _assistant = new();
    private readonly FakeItsm _itsm = new();

    public void Dispose() => _factory.Dispose();

    private WebApplicationFactory<Program> Host(Dictionary<string, string>? settings = null) => _factory.WithWebHostBuilder(b =>
    {
        foreach (var (key, value) in settings ?? [])
        {
            b.UseSetting(key, value);
        }
        b.ConfigureTestServices(services =>
        {
            services.AddSingleton<ISupportAssistant>(_assistant);
            services.AddHttpClient(ItsmConnector.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => _itsm);
        });
    });

    private static HttpClient As(WebApplicationFactory<Program> host, TestUser user)
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, user.ObjectId.ToString());
        if (user.Roles.Length > 0)
        {
            client.DefaultRequestHeaders.Add(TestAuthHandler.RolesHeader, string.Join(',', user.Roles));
        }
        return client;
    }

    private static async Task<SupportChatDto> SendAsync(HttpClient client, Guid org, string text)
    {
        var response = await client.PostAsJsonAsync($"/api/v1/organizations/{org}/support/messages", new SendSupportMessageRequest(text), Json);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<SupportChatDto>(Json))!;
    }

    [Fact]
    public async Task Assistant_AnswersInTheChat_WithTheWholeConversationAsContext()
    {
        var user = TestUser.Customer();
        var org = await _factory.SeedOrganizationAsync("Contoso " + Guid.NewGuid(), (user.ObjectId, OrganizationRole.CustomerUser));
        using var host = Host();
        var client = As(host, user);
        _assistant.Replies.Enqueue(new("Business Premium incluye Intune y Defender for Business."));
        _assistant.Replies.Enqueue(new("Sí, puedes combinarlo con Exchange Online Plan 2."));

        var empty = await client.GetFromJsonAsync<SupportChatDto>($"/api/v1/organizations/{org.Id}/support/conversation", Json);
        var first = await SendAsync(client, org.Id, "¿Qué incluye Business Premium?");
        var second = await SendAsync(client, org.Id, "¿Y puedo combinarlo?");
        var invalid = await client.PostAsJsonAsync($"/api/v1/organizations/{org.Id}/support/messages", new SendSupportMessageRequest("  "), Json);

        Assert.Null(empty!.ConversationId);
        Assert.True(empty.AssistantAvailable);
        Assert.Equal(SupportConversationStatus.Open, first.Status);
        Assert.Null(second.Case);
        Assert.Equal(
            [SupportMessageRole.Customer, SupportMessageRole.Assistant, SupportMessageRole.Customer, SupportMessageRole.Assistant],
            second.Messages.Select(m => m.Role));
        Assert.Equal(first.ConversationId, second.ConversationId);
        // The second call saw the first exchange and the new question, and no customer data was sent as context.
        Assert.Equal(["¿Qué incluye Business Premium?", "Business Premium incluye Intune y Defender for Business.", "¿Y puedo combinarlo?"], _assistant.Calls[1].Conversation.Select(t => t.Text));
        Assert.Empty(_assistant.Calls[1].Context.Subscriptions);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    [Fact]
    public async Task UnresolvedRequest_BecomesAnL1Case_ThePartnerAnswersInTheSameThread()
    {
        var user = TestUser.Customer();
        var colleague = TestUser.Customer();
        var org = await _factory.SeedOrganizationAsync("Contoso " + Guid.NewGuid(),
            (user.ObjectId, OrganizationRole.CustomerUser), (colleague.ObjectId, OrganizationRole.CustomerAdmin));
        using var host = Host();
        var client = As(host, user);
        var op = As(host, TestUser.Operator());
        _assistant.Replies.Enqueue(new("Lo paso a un agente.", new AssistantEscalation("Buzón compartido sin acceso", "Probó quitar y volver a dar permisos.", "Exchange Online", SupportSeverity.High)));

        var chat = await SendAsync(client, org.Id, "Nadie puede abrir el buzón ventas@ desde ayer.");
        var supportCase = chat.Case!;
        var inbox = await op.GetFromJsonAsync<List<SupportCaseDto>>("/api/v1/support/cases?open=true&level=L1", Json);
        var note = await op.PostAsJsonAsync($"/api/v1/support/cases/{supportCase.Id}/reply", new ReplyToCaseRequest("Revisar si hay retención de litigio.", Internal: true), Json);
        var reply = await op.PostAsJsonAsync($"/api/v1/support/cases/{supportCase.Id}/reply", new ReplyToCaseRequest("Ya restablecimos los permisos, ¿puedes probar?"), Json);
        var detail = (await reply.Content.ReadFromJsonAsync<SupportCaseDetailDto>(Json))!;
        var seenByCustomer = await client.GetFromJsonAsync<SupportChatDto>($"/api/v1/organizations/{org.Id}/support/conversation", Json);
        var followUp = await SendAsync(client, org.Id, "Sigue igual.");
        var afterFollowUp = await op.GetFromJsonAsync<SupportCaseDetailDto>($"/api/v1/support/cases/{supportCase.Id}", Json);

        var customerCannotList = await client.GetAsync("/api/v1/support/cases");
        var customerCannotReply = await client.PostAsJsonAsync($"/api/v1/support/cases/{supportCase.Id}/reply", new ReplyToCaseRequest("x"), Json);
        var financeCannotReply = await As(host, TestUser.Finance()).PostAsJsonAsync($"/api/v1/support/cases/{supportCase.Id}/reply", new ReplyToCaseRequest("x"), Json);
        var colleagueChat = await As(host, colleague).GetFromJsonAsync<SupportChatDto>($"/api/v1/organizations/{org.Id}/support/conversation", Json);
        var outbox = await _factory.WithDbAsync(db => db.OutboxMessages.AsNoTracking().Where(m => m.OrganizationId == org.Id).ToListAsync());

        Assert.Equal(SupportConversationStatus.Escalated, chat.Status);
        Assert.StartsWith("SUP-", supportCase.Number);
        Assert.Equal((SupportCaseStatus.New, SupportLevel.L1), (supportCase.Status, supportCase.Level));
        Assert.Contains(supportCase.Number, chat.Messages[^1].Body);
        var listed = Assert.Single(inbox!, c => c.Id == supportCase.Id);
        Assert.Equal((org.Name, "Exchange Online", SupportSeverity.High), (listed.OrganizationName, listed.Product, listed.Severity));
        Assert.Equal(HttpStatusCode.OK, note.StatusCode);
        Assert.Equal(SupportCaseStatus.WaitingCustomer, detail.Case.Status);
        Assert.NotNull(detail.Case.AssignedTo);
        Assert.Contains(detail.Messages, m => m.IsInternal);
        // The customer reads the agent's answer in the chat, never the internal note.
        Assert.Contains(seenByCustomer!.Messages, m => m.Role == SupportMessageRole.Agent && m.Body.StartsWith("Ya restablecimos", StringComparison.Ordinal));
        Assert.DoesNotContain(seenByCustomer.Messages, m => m.IsInternal || m.Body.Contains("litigio", StringComparison.Ordinal));
        // With an agent on the case the assistant stays out, and the customer's answer moves the case again.
        Assert.Single(_assistant.Calls);
        Assert.Equal(SupportMessageRole.Customer, followUp.Messages[^1].Role);
        Assert.Equal(SupportCaseStatus.InProgress, afterFollowUp!.Case.Status);
        Assert.Equal(HttpStatusCode.Forbidden, customerCannotList.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, customerCannotReply.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, financeCannotReply.StatusCode);
        // Conversations are personal: another member of the same organization starts from an empty chat.
        Assert.Null(colleagueChat!.ConversationId);
        Assert.Contains(outbox, m => m.Type == "SupportCaseOpened" && m.Payload.Contains(supportCase.Number, StringComparison.Ordinal));
    }

    [Fact]
    public async Task CustomerAsksForAnAgent_AndWithoutAModel_TheChatOpensTheCaseDirectly()
    {
        var user = TestUser.Customer();
        var outsider = TestUser.Customer();
        var org = await _factory.SeedOrganizationAsync("Contoso " + Guid.NewGuid(), (user.ObjectId, OrganizationRole.CustomerUser));
        using var host = Host();
        var client = As(host, user);
        _assistant.Replies.Enqueue(new("Prueba reiniciar Teams."));

        var tooEarly = await client.PostAsJsonAsync($"/api/v1/organizations/{org.Id}/support/escalate", new EscalateChatRequest(null), Json);
        await SendAsync(client, org.Id, "Teams no abre.");
        var escalated = await client.PostAsJsonAsync($"/api/v1/organizations/{org.Id}/support/escalate", new EscalateChatRequest("Ya lo reinicié tres veces."), Json);
        var chat = (await escalated.Content.ReadFromJsonAsync<SupportChatDto>(Json))!;
        var again = await client.PostAsJsonAsync($"/api/v1/organizations/{org.Id}/support/escalate", new EscalateChatRequest(null), Json);
        var closed = await client.PostAsync($"/api/v1/organizations/{org.Id}/support/close", null);
        var afterClose = await _factory.WithDbAsync(db => db.SupportCases.AsNoTracking().SingleAsync(c => c.Id == chat.Case!.Id));
        var foreign = await As(host, outsider).GetAsync($"/api/v1/organizations/{org.Id}/support/conversation");

        _assistant.Available = false;
        var direct = await SendAsync(client, org.Id, "Necesito ayuda con una factura de Azure.");

        Assert.Equal(HttpStatusCode.BadRequest, tooEarly.StatusCode);
        Assert.Equal("Teams no abre.", chat.Case!.Subject);
        Assert.Equal(chat.Case.Id, (await again.Content.ReadFromJsonAsync<SupportChatDto>(Json))!.Case!.Id);
        Assert.Null((await closed.Content.ReadFromJsonAsync<SupportChatDto>(Json))!.ConversationId);
        Assert.Equal(SupportCaseStatus.Resolved, afterClose.Status);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        // A new conversation, and with no model configured the first message is already a case.
        Assert.NotEqual(chat.ConversationId, direct.ConversationId);
        Assert.False(direct.AssistantAvailable);
        Assert.Equal(SupportCaseStatus.New, direct.Case!.Status);
        Assert.DoesNotContain(direct.Messages, m => m.Role == SupportMessageRole.Assistant);
    }

    [Fact]
    public async Task EscalationToL2_SendsASignedTicketToTheItsmTool_AndKeepsItsReference()
    {
        var user = TestUser.Customer();
        var org = await _factory.SeedOrganizationAsync("Contoso " + Guid.NewGuid(), (user.ObjectId, OrganizationRole.CustomerUser));
        using var host = Host(new()
        {
            ["Support:Itsm:Enabled"] = "true",
            ["Support:Itsm:DisplayName"] = "Jira Service Management",
            ["Support:Itsm:Url"] = "https://itsm.test/hooks/cases",
            ["Support:Itsm:AuthHeaderName"] = "Authorization",
            ["Support:Itsm:AuthHeaderValue"] = "Bearer test-token",
            ["Support:Itsm:SigningSecret"] = "test-secret",
            ["Support:Itsm:TicketUrlTemplate"] = "https://itsm.test/browse/{id}",
        });
        var client = As(host, user);
        var op = As(host, TestUser.Operator());
        _assistant.Replies.Enqueue(new("", new AssistantEscalation("VPN de Azure caída", "El túnel S2S no levanta.", "Azure", SupportSeverity.Critical)));
        var supportCase = (await SendAsync(client, org.Id, "Se cayó la VPN hacia Azure.")).Case!;
        await op.PostAsJsonAsync($"/api/v1/support/cases/{supportCase.Id}/reply", new ReplyToCaseRequest("Nota interna para L2.", Internal: true), Json);

        var settings = await op.GetFromJsonAsync<SupportSettingsDto>("/api/v1/support/settings", Json);
        var invalid = await op.PostAsJsonAsync($"/api/v1/support/cases/{supportCase.Id}/escalate", new EscalateCaseRequest(SupportLevel.L1, "corto"), Json);
        _itsm.Status = HttpStatusCode.InternalServerError;
        var failed = await op.PostAsJsonAsync($"/api/v1/support/cases/{supportCase.Id}/escalate", new EscalateCaseRequest(SupportLevel.L2, "Requiere revisión de redes."), Json);
        var unchanged = await op.GetFromJsonAsync<SupportCaseDetailDto>($"/api/v1/support/cases/{supportCase.Id}", Json);
        _itsm.Status = HttpStatusCode.Created;
        var escalated = await op.PostAsJsonAsync($"/api/v1/support/cases/{supportCase.Id}/escalate", new EscalateCaseRequest(SupportLevel.L2, "Requiere revisión de redes."), Json);
        var detail = (await escalated.Content.ReadFromJsonAsync<SupportCaseDetailDto>(Json))!;
        var chat = await client.GetFromJsonAsync<SupportChatDto>($"/api/v1/organizations/{org.Id}/support/conversation", Json);
        var resolved = await op.PostAsJsonAsync($"/api/v1/support/cases/{supportCase.Id}/status", new UpdateCaseStatusRequest(SupportCaseStatus.Resolved), Json);
        var lateEscalation = await op.PostAsJsonAsync($"/api/v1/support/cases/{supportCase.Id}/escalate", new EscalateCaseRequest(SupportLevel.L3, "Escalar a fabricante."), Json);

        Assert.Equal(new SupportSettingsDto(true, "claude-opus-5-5", true, "Jira Service Management"), settings);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal(HttpStatusCode.BadGateway, failed.StatusCode);
        Assert.Equal((SupportLevel.L1, null), (unchanged!.Case.Level, unchanged.Case.ExternalTicketId));
        Assert.Equal(HttpStatusCode.OK, escalated.StatusCode);
        Assert.Equal((SupportLevel.L2, "SD-42", "https://itsm.test/browse/SD-42", "Jira Service Management"),
            (detail.Case.Level, detail.Case.ExternalTicketId, detail.Case.ExternalTicketUrl, detail.Case.ExternalSystem));

        var (request, body) = _itsm.Requests[^1];
        Assert.Equal("Bearer test-token", request.Headers.GetValues("Authorization").Single());
        var expected = "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes("test-secret"), Encoding.UTF8.GetBytes(body)));
        Assert.Equal(expected, request.Headers.GetValues(ItsmConnector.SignatureHeader).Single());
        using var payload = JsonDocument.Parse(body);
        Assert.Equal("L2", payload.RootElement.GetProperty("level").GetString());
        Assert.Equal(supportCase.Number, payload.RootElement.GetProperty("case").GetProperty("number").GetString());
        Assert.Equal("Critical", payload.RootElement.GetProperty("case").GetProperty("severity").GetString());
        Assert.Contains(payload.RootElement.GetProperty("transcript").EnumerateArray(), m => m.GetProperty("role").GetString() == "InternalNote");

        // The customer learns the case moved up, without the ticket reference or the agents' notes.
        Assert.Contains(chat!.Messages, m => m.Body.Contains("nivel 2", StringComparison.Ordinal));
        Assert.DoesNotContain(chat.Messages, m => m.Body.Contains("SD-42", StringComparison.Ordinal) || m.Body.Contains("Nota interna", StringComparison.Ordinal));
        Assert.Equal(HttpStatusCode.OK, resolved.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, lateEscalation.StatusCode);
    }

    [Fact]
    public void AssistantRequest_AlternatesTurns_AndEscalationInputIsValidated()
    {
        var messages = ClaudeSupportAssistant.ToMessages(
        [
            new(SupportMessageRole.System, "Bienvenido"),
            new(SupportMessageRole.Customer, "Hola"),
            new(SupportMessageRole.Customer, "Tengo un problema"),
            new(SupportMessageRole.Assistant, "Cuéntame"),
            new(SupportMessageRole.Agent, "Soy Ana"),
            new(SupportMessageRole.Customer, "Gracias"),
        ], limit: 40);
        var request = ClaudeSupportAssistant.BuildRequest(new AssistantOptions(), new AssistantContext(["Microsoft 365 Business Premium × 25 (P1Y, monthly)"]),
            [new(SupportMessageRole.Customer, "Hola")]);
        var directOptions = new AssistantOptions { Provider = AssistantProvider.Anthropic, ApiKey = "test-key" };
        var direct = ClaudeSupportAssistant.BuildRequest(directOptions, new AssistantContext([]), [new(SupportMessageRole.Customer, "Hola")]);
        var foundry = new AssistantOptions { FoundryResource = "contoso-foundry", ApiKey = "test-key" };
        var escalation = ClaudeSupportAssistant.ParseEscalation(new Dictionary<string, JsonElement>
        {
            ["subject"] = JsonSerializer.SerializeToElement(new string('x', 500)),
            ["severity"] = JsonSerializer.SerializeToElement("urgentísimo"),
            ["product"] = JsonSerializer.SerializeToElement(42),
        });

        Assert.Equal(3, messages.Count);
        Assert.Contains("claude-opus-5-5", request.Model.ToString(), StringComparison.Ordinal);
        Assert.Equal(2, request.Tools!.Count);
        // SUPPORT-02: answers of about 120 words need a short output limit and few searches.
        Assert.Equal((2048, 2), (new AssistantOptions().MaxTokens, new AssistantOptions().WebSearchMaxUses));
        // Microsoft Foundry is the default provider: no assistant until a resource is named, and no server-side
        // fallbacks, which only the Claude API offers.
        Assert.False(new AssistantOptions().IsConfigured);
        Assert.True(foundry.IsConfigured);
        Assert.True(directOptions.IsConfigured);
        Assert.Null(request.Fallbacks);
        Assert.NotNull(direct.Fallbacks);
        Assert.IsType<Anthropic.Foundry.AnthropicFoundryClient>(ClaudeSupportAssistant.CreateClient(foundry));
        Assert.IsType<Anthropic.AnthropicClient>(ClaudeSupportAssistant.CreateClient(directOptions));
        Assert.Equal(SupportCase.SubjectMaxLength, escalation.Subject.Length);
        Assert.Equal((SupportSeverity.Medium, null, ""), (escalation.Severity, escalation.Product, escalation.Summary));
    }

    [Fact]
    public async Task IdleConversation_IsClosed_AndTheAssistantStopsAnsweringOverTheUsageQuota()
    {
        var clock = new SettableTimeProvider(new DateTimeOffset(2026, 11, 12, 15, 0, 0, TimeSpan.Zero));
        using var factory = new ApiFactory { Settings = new() { ["Support:Assistant:DailyAnswersPerUser"] = "2" }, Clock = clock };
        var user = TestUser.Customer();
        var org = await factory.SeedOrganizationAsync("Contoso " + Guid.NewGuid(), (user.ObjectId, OrganizationRole.CustomerUser));
        using var host = factory.WithWebHostBuilder(b => b.ConfigureTestServices(services => services.AddSingleton<ISupportAssistant>(_assistant)));
        var client = As(host, user);
        _assistant.Replies.Enqueue(new("Primera respuesta."));
        _assistant.Replies.Enqueue(new("Segunda respuesta."));
        _assistant.Replies.Enqueue(new("Tercera respuesta."));

        var first = await SendAsync(client, org.Id, "¿Cómo activo MFA?");
        clock.Now = clock.Now.AddMinutes(29);
        var stillOpen = await client.GetFromJsonAsync<SupportChatDto>($"/api/v1/organizations/{org.Id}/support/conversation", Json);
        clock.Now = clock.Now.AddMinutes(2);
        var afterIdle = await client.GetFromJsonAsync<SupportChatDto>($"/api/v1/organizations/{org.Id}/support/conversation", Json);
        var second = await SendAsync(client, org.Id, "¿Y en Teams?");
        clock.Now = clock.Now.AddMinutes(45);
        // Written in a chat that went quiet: a new conversation starts and says why. The daily quota (2) is used up.
        var overQuota = await SendAsync(client, org.Id, "Otra pregunta");
        clock.Now = clock.Now.AddDays(1);
        var nextDay = await SendAsync(client, org.Id, "¿Qué es Purview?");

        Assert.Equal(first.ConversationId, stillOpen!.ConversationId);
        Assert.Null(afterIdle!.ConversationId);
        Assert.NotEqual(first.ConversationId, second.ConversationId);
        Assert.Equal([SupportMessageRole.Customer, SupportMessageRole.Assistant], second.Messages.Select(m => m.Role));
        Assert.Equal([SupportEndpoints.IdleNotice, "Otra pregunta", SupportEndpoints.DailyQuotaNotice], overQuota.Messages.Select(m => m.Body));
        Assert.Equal(SupportConversationStatus.Open, overQuota.Status);
        Assert.Equal(2, _assistant.Calls.Count - 1);
        Assert.Equal("Tercera respuesta.", nextDay.Messages[^1].Body);
    }

    private sealed class FakeAssistant : ISupportAssistant
    {
        public bool Available { get; set; } = true;
        public Queue<AssistantReply> Replies { get; } = new();
        public List<(AssistantContext Context, IReadOnlyList<AssistantTurn> Conversation)> Calls { get; } = [];

        public bool IsAvailable => Available;

        public Task<AssistantReply> ReplyAsync(AssistantContext context, IReadOnlyList<AssistantTurn> conversation, CancellationToken ct)
        {
            Calls.Add((context, conversation));
            return Task.FromResult(Replies.Dequeue());
        }
    }

    private sealed class FakeItsm : HttpMessageHandler
    {
        public HttpStatusCode Status { get; set; } = HttpStatusCode.Created;
        public List<(HttpRequestMessage Request, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request, await request.Content!.ReadAsStringAsync(cancellationToken)));
            return new HttpResponseMessage(Status) { Content = JsonContent.Create(new { key = "SD-42" }) };
        }
    }
}
