using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Notifications;
using CspCommerce.Api.Support;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace CspCommerce.Api.Tests;

/// <summary>
/// SUPPORT-02: writes of the chat and the console never fail because another one got there first, the assistant's answer
/// is never lost, and the customer is told when an agent answers or the case moves.
/// </summary>
public sealed class SupportConcurrencyTests : IDisposable
{
    private static readonly JsonSerializerOptions Json = HttpClientJson.Options;
    private readonly ApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    // The plan's session limit (SUPPORT-05) is not what these tests are about: six tabs write in one conversation.
    private WebApplicationFactory<Program> Host(ISupportAssistant assistant, TimeProvider? clock = null) => _factory.WithWebHostBuilder(b =>
        b.UseSetting("Support:Assistant:SessionAnswers:NoPlan", "0").ConfigureTestServices(services =>
        {
            services.AddSingleton(assistant);
            if (clock is not null)
            {
                services.AddSingleton(clock);
            }
        }));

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

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, Guid org, string text) =>
        client.PostAsJsonAsync($"/api/v1/organizations/{org}/support/messages", new SendSupportMessageRequest(text), Json);

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<T>(Json))!;
    }

    private Task<List<SupportMessage>> MessagesAsync(Guid conversationId) =>
        _factory.WithDbAsync(db => db.SupportMessages.AsNoTracking().Where(m => m.ConversationId == conversationId).OrderBy(m => m.Sequence).ToListAsync());

    private Task<List<SupportConversation>> ConversationsAsync(Guid org, Guid user) =>
        _factory.WithDbAsync(db => db.SupportConversations.AsNoTracking().Where(c => c.OrganizationId == org && c.UserObjectId == user).ToListAsync());

    private static void AssertNumbered(List<SupportMessage> messages, int messageCount)
    {
        Assert.Equal(Enumerable.Range(1, messages.Count), messages.Select(m => m.Sequence));
        Assert.Equal(messages.Count, messageCount);
    }

    [Fact]
    public async Task AnswerOfTheModel_IsSaved_WhenTheCustomerAndAnAgentWroteWhileItWasWorking()
    {
        var user = TestUser.Customer();
        var org = await _factory.SeedOrganizationAsync("Contoso " + Guid.NewGuid(), (user.ObjectId, OrganizationRole.CustomerUser));
        var assistant = new GatedAssistant();
        using var host = Host(assistant);
        var firstTab = As(host, user);
        var secondTab = As(host, user);
        var op = As(host, TestUser.Operator());

        var pending = SendAsync(firstTab, org.Id, "¿Cómo recupero un buzón eliminado?");
        await assistant.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
        // While the model works: the customer asks for an agent in another tab, the agent answers and writes a note,
        // and the customer writes again.
        var escalated = await ReadAsync<SupportChatDto>(await secondTab.PostAsJsonAsync($"/api/v1/organizations/{org.Id}/support/escalate", new EscalateChatRequest(null), Json));
        var caseId = escalated.Case!.Id;
        var agentReply = await op.PostAsJsonAsync($"/api/v1/support/cases/{caseId}/reply", new ReplyToCaseRequest("Hola, soy Ana de soporte."), Json);
        var note = await op.PostAsJsonAsync($"/api/v1/support/cases/{caseId}/reply", new ReplyToCaseRequest("Revisar retención.", Internal: true), Json);
        var customerAgain = await SendAsync(secondTab, org.Id, "Gracias, Ana.");
        // The model also wanted to open a case: the one the customer opened is kept, and the paid answer is saved.
        assistant.Release.SetResult(new("Puedes restaurarlo desde el centro de administración de Exchange.",
            new AssistantEscalation("Buzón eliminado", "Pide restaurar.", "Exchange Online", SupportSeverity.Medium)));
        var answered = await ReadAsync<SupportChatDto>(await pending);

        var messages = await MessagesAsync(escalated.ConversationId!.Value);
        var conversation = Assert.Single(await ConversationsAsync(org.Id, user.ObjectId));
        var cases = await _factory.WithDbAsync(db => db.SupportCases.AsNoTracking().Where(c => c.ConversationId == conversation.Id).ToListAsync());

        Assert.Equal(HttpStatusCode.OK, agentReply.StatusCode);
        Assert.Equal(HttpStatusCode.OK, note.StatusCode);
        Assert.Equal(HttpStatusCode.OK, customerAgain.StatusCode);
        Assert.Equal(escalated.ConversationId, answered.ConversationId);
        Assert.Contains(answered.Messages, m => m.Role == SupportMessageRole.Assistant && m.Body.StartsWith("Puedes restaurarlo", StringComparison.Ordinal));
        Assert.DoesNotContain(answered.Messages, m => m.IsInternal);
        Assert.Equal(SupportConversationStatus.Escalated, answered.Status);
        Assert.Equal(caseId, Assert.Single(cases).Id);
        Assert.Equal(
            [SupportMessageRole.Customer, SupportMessageRole.System, SupportMessageRole.Agent, SupportMessageRole.Agent, SupportMessageRole.Customer, SupportMessageRole.Assistant],
            messages.Select(m => m.Role));
        AssertNumbered(messages, conversation.MessageCount);
    }

    // 24 tabs: more writers on one conversation than a request has attempts (MaxWriteAttempts). Before the writes of one
    // conversation were serialized, each attempt could lose to any write that committed meanwhile, and on PostgreSQL some
    // requests ran out of attempts and answered 500 (seen in CI with 6 tabs on a busy runner).
    [Theory]
    [InlineData(6)]
    [InlineData(24)]
    public async Task SimultaneousMessages_OfOneUser_ShareOneConversation_AndEveryAnswerIsKept(int tabs)
    {
        var user = TestUser.Customer();
        var org = await _factory.SeedOrganizationAsync("Contoso " + Guid.NewGuid(), (user.ObjectId, OrganizationRole.CustomerUser));
        var assistant = new EchoAssistant();
        using var host = Host(assistant);

        // A double click and several tabs: every request may be the one that starts the conversation.
        var responses = await Task.WhenAll(Enumerable.Range(1, tabs).Select(i => SendAsync(As(host, user), org.Id, $"Pregunta {i}")));

        var conversation = Assert.Single(await ConversationsAsync(org.Id, user.ObjectId));
        var messages = await MessagesAsync(conversation.Id);
        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal(SupportConversationStatus.Open, conversation.Status);
        Assert.Equal(Enumerable.Range(1, tabs).Select(i => $"Pregunta {i}").Order(), messages.Where(m => m.Role == SupportMessageRole.Customer).Select(m => m.Body).Order());
        Assert.Equal(tabs, messages.Count(m => m.Role == SupportMessageRole.Assistant));
        AssertNumbered(messages, conversation.MessageCount);
    }

    [Fact]
    public async Task AgentsAndTheCustomer_WritingAtOnce_AllSucceed()
    {
        var user = TestUser.Customer();
        var org = await _factory.SeedOrganizationAsync("Contoso " + Guid.NewGuid(), (user.ObjectId, OrganizationRole.CustomerUser));
        var assistant = new EchoAssistant { Available = false };
        using var host = Host(assistant);
        var customer = As(host, user);
        var chat = await ReadAsync<SupportChatDto>(await SendAsync(customer, org.Id, "No puedo entrar a Teams."));
        var caseId = chat.Case!.Id;

        var writes = new List<Task<HttpResponseMessage>>();
        for (var i = 1; i <= 4; i++)
        {
            writes.Add(As(host, TestUser.Operator()).PostAsJsonAsync($"/api/v1/support/cases/{caseId}/reply", new ReplyToCaseRequest($"Respuesta {i}"), Json));
            writes.Add(As(host, TestUser.Operator()).PostAsJsonAsync($"/api/v1/support/cases/{caseId}/reply", new ReplyToCaseRequest($"Nota {i}", Internal: true), Json));
            writes.Add(SendAsync(As(host, user), org.Id, $"Mensaje {i}"));
        }
        writes.Add(As(host, TestUser.Operator()).PostAsync($"/api/v1/support/cases/{caseId}/assign", null));
        writes.Add(As(host, TestUser.Operator()).PostAsJsonAsync($"/api/v1/support/cases/{caseId}/status", new UpdateCaseStatusRequest(SupportCaseStatus.InProgress), Json));
        var responses = await Task.WhenAll(writes);

        var conversation = Assert.Single(await ConversationsAsync(org.Id, user.ObjectId));
        var messages = await MessagesAsync(conversation.Id);
        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal(4, messages.Count(m => m.Role == SupportMessageRole.Agent && !m.IsInternal));
        Assert.Equal(4, messages.Count(m => m.IsInternal));
        Assert.Equal(5, messages.Count(m => m.Role == SupportMessageRole.Customer));
        AssertNumbered(messages, conversation.MessageCount);
    }

    [Fact]
    public void ConversationIds_AreStablePerUserAndOrdinal()
    {
        var (org, user) = (Guid.NewGuid(), Guid.NewGuid());

        Assert.Equal(SupportEndpoints.ConversationId(org, user, 0), SupportEndpoints.ConversationId(org, user, 0));
        Assert.NotEqual(SupportEndpoints.ConversationId(org, user, 0), SupportEndpoints.ConversationId(org, user, 1));
        Assert.NotEqual(SupportEndpoints.ConversationId(org, user, 0), SupportEndpoints.ConversationId(Guid.NewGuid(), user, 0));
        Assert.Equal(8, SupportEndpoints.ConversationId(org, user, 3).Version);
    }

    [Fact]
    public async Task Customer_IsNotified_WhenAnAgentAnswers_OrTheCaseMoves_AtMostOncePerInterval()
    {
        var user = TestUser.Customer();
        var admin = TestUser.Customer();
        var org = await _factory.SeedOrganizationAsync("Contoso " + Guid.NewGuid(),
            (user.ObjectId, OrganizationRole.CustomerUser), (admin.ObjectId, OrganizationRole.CustomerAdmin));
        await _factory.WithDbAsync(async db =>
        {
            foreach (var m in await db.OrganizationMemberships.Where(m => m.OrganizationId == org.Id).ToListAsync())
            {
                m.Email = m.UserObjectId == user.ObjectId ? "usuario@contoso.test" : "admin@contoso.test";
            }
            return await db.SaveChangesAsync();
        });
        var clock = new SettableTimeProvider(new DateTimeOffset(2026, 11, 12, 15, 0, 0, TimeSpan.Zero));
        using var host = Host(new EchoAssistant { Available = false }, clock);
        var customer = As(host, user);
        var op = As(host, TestUser.Operator());
        var caseId = (await ReadAsync<SupportChatDto>(await SendAsync(customer, org.Id, "Necesito ayuda con Intune."))).Case!.Id;
        Task<HttpResponseMessage> Reply(string text, bool @internal = false) =>
            op.PostAsJsonAsync($"/api/v1/support/cases/{caseId}/reply", new ReplyToCaseRequest(text, @internal), Json);
        Task<List<OutboxMessage>> Notices() => _factory.WithDbAsync(db => db.OutboxMessages.AsNoTracking()
            .Where(m => m.OrganizationId == org.Id && m.Type == nameof(SupportCaseUpdated)).OrderBy(m => m.OccurredAtMs).ToListAsync());

        await Reply("Nota solo para agentes.", @internal: true);
        var afterNote = await Notices();
        await Reply("Hola, ¿qué dispositivo es?");
        await Reply("¿Y qué versión de Windows?");
        var afterReplies = await Notices();
        clock.Now = clock.Now.AddMinutes(16);
        await op.PostAsJsonAsync($"/api/v1/support/cases/{caseId}/status", new UpdateCaseStatusRequest(SupportCaseStatus.Resolved), Json);
        var notices = await Notices();

        Assert.Empty(afterNote);
        Assert.Single(afterReplies);
        Assert.Equal(2, notices.Count);

        // Delivered only to the customer who opened the case, never to the organization's administrators, and without
        // the agents' text.
        var email = new RecordingSender();
        await Dispatcher(clock, email).ProcessDueAsync(default);
        var delivered = email.Deliveries.Where(d => d.Content.EventType == nameof(SupportCaseUpdated)).ToList();

        Assert.Equal(2, delivered.Count);
        Assert.All(delivered, d =>
        {
            Assert.Equal(["usuario@contoso.test"], d.Recipients);
            Assert.Equal(NotificationAudience.Customer, d.Content.Audience);
            var text = d.Content.Subject + d.Content.Summary + string.Join(' ', d.Content.Facts.Select(f => f.Value));
            Assert.DoesNotContain("Nota solo", text, StringComparison.Ordinal);
            Assert.DoesNotContain("dispositivo", text, StringComparison.Ordinal);
        });
        Assert.Contains(delivered, d => d.Content.Title == "Nueva respuesta de soporte");
        Assert.Contains(delivered, d => d.Content.Title == "Caso de soporte resuelto");

        // With email off (only the log channel, as when Mail.Send is not granted) the notice is still processed.
        clock.Now = clock.Now.AddMinutes(16);
        await customer.PostAsJsonAsync($"/api/v1/organizations/{org.Id}/support/messages", new SendSupportMessageRequest("Volvió a fallar."), Json);
        await Reply("Lo revisamos de nuevo.");
        var logOnly = await Dispatcher(clock, new LogNotificationSender(NullLogger<LogNotificationSender>.Instance)).ProcessDueAsync(default);

        Assert.Equal((1, 0), (logOnly.Sent, logOnly.Failed));
        Assert.Equal(3, (await Notices()).Count);
    }

    private NotificationDispatcher Dispatcher(TimeProvider clock, INotificationSender sender) =>
        new(_factory.Services.GetRequiredService<IServiceScopeFactory>(), new NotificationChannels([sender]),
            Microsoft.Extensions.Options.Options.Create(new NotificationOptions { PortalBaseUrl = "https://portal.test" }), clock, NullLogger<NotificationDispatcher>.Instance);

    [Fact]
    public async Task CustomerNotices_CanBeTurnedOff()
    {
        var user = TestUser.Customer();
        var org = await _factory.SeedOrganizationAsync("Contoso " + Guid.NewGuid(), (user.ObjectId, OrganizationRole.CustomerUser));
        using var host = _factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Support:CustomerNotices:Enabled", "false");
            b.ConfigureTestServices(services => services.AddSingleton<ISupportAssistant>(new EchoAssistant { Available = false }));
        });
        var caseId = (await ReadAsync<SupportChatDto>(await SendAsync(As(host, user), org.Id, "Ayuda con Teams."))).Case!.Id;

        var reply = await As(host, TestUser.Operator()).PostAsJsonAsync($"/api/v1/support/cases/{caseId}/reply", new ReplyToCaseRequest("Hola."), Json);

        Assert.Equal(HttpStatusCode.OK, reply.StatusCode);
        Assert.False(await _factory.WithDbAsync(db => db.OutboxMessages.AnyAsync(m => m.OrganizationId == org.Id && m.Type == nameof(SupportCaseUpdated))));
    }

    private sealed record Delivery(NotificationContent Content, IReadOnlyList<string> Recipients);

    private sealed class RecordingSender : INotificationSender
    {
        public ConcurrentBag<Delivery> Deliveries { get; } = [];
        public string Channel => "email";
        public bool Handles(NotificationAudience audience) => true;

        public Task SendAsync(NotificationContent content, IReadOnlyList<string> recipients, CancellationToken ct)
        {
            Deliveries.Add(new Delivery(content, recipients));
            return Task.CompletedTask;
        }
    }

    /// <summary>Holds the first answer until the test releases it, as a slow model call would.</summary>
    private sealed class GatedAssistant : ISupportAssistant
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<AssistantReply> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool IsAvailable => true;

        public async Task<AssistantReply> ReplyAsync(AssistantContext context, IReadOnlyList<AssistantTurn> conversation, CancellationToken ct)
        {
            Entered.TrySetResult();
            return await Release.Task.WaitAsync(TimeSpan.FromSeconds(60), ct);
        }
    }

    /// <summary>Answers every question at once, from any number of requests in parallel.</summary>
    private sealed class EchoAssistant : ISupportAssistant
    {
        public bool Available { get; init; } = true;
        public bool IsAvailable => Available;

        public Task<AssistantReply> ReplyAsync(AssistantContext context, IReadOnlyList<AssistantTurn> conversation, CancellationToken ct) =>
            Task.FromResult(new AssistantReply("Respuesta a: " + conversation[^1].Text));
    }
}
