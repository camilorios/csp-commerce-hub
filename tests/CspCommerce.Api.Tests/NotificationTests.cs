using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Marketplace;
using CspCommerce.Api.Notifications;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.Tests;

/// <summary>Diagnóstico BE-10: transactional outbox of domain events, delivery with retries, and the channels.</summary>
public sealed class NotificationTests : IDisposable
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;
    private readonly ApiFactory _factory = new();
    private readonly TestUser _admin = TestUser.Customer();
    private readonly TestUser _user = TestUser.Customer();
    private readonly TestUser _operator = TestUser.Operator();

    public void Dispose() => _factory.Dispose();

    private sealed class ManualClock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed record Delivery(string Channel, NotificationContent Content, IReadOnlyList<string> Recipients);

    private sealed class RecordingSender(string channel, NotificationAudience? only = null) : INotificationSender
    {
        public List<Delivery> Deliveries { get; } = [];
        public int FailuresLeft { get; set; }
        public string Channel => channel;
        public bool Handles(NotificationAudience audience) => only is null || audience == only;

        public Task SendAsync(NotificationContent content, IReadOnlyList<string> recipients, CancellationToken ct)
        {
            if (FailuresLeft > 0)
            {
                FailuresLeft--;
                throw new NotificationDeliveryException($"{channel} no disponible");
            }
            Deliveries.Add(new Delivery(channel, content, recipients));
            return Task.CompletedTask;
        }
    }

    private static NotificationOptions Options(int maxAttempts = 8) => new()
    {
        PortalBaseUrl = "https://portal.test",
        PartnerRecipients = ["ops@partner.test", "OPS@partner.test"],
        Worker = new OutboxWorkerOptions { MaxAttempts = maxAttempts, BaseRetryDelay = TimeSpan.FromSeconds(30), MaxRetryDelay = TimeSpan.FromMinutes(5) },
    };

    private NotificationDispatcher Dispatcher(TimeProvider clock, NotificationOptions options, params INotificationSender[] senders) =>
        new(_factory.Services.GetRequiredService<IServiceScopeFactory>(), new NotificationChannels(senders),
            Microsoft.Extensions.Options.Options.Create(options), clock, NullLogger<NotificationDispatcher>.Instance);

    private async Task<(Organization Org, CatalogItem Item)> SeedAsync()
    {
        var org = await _factory.SeedOrganizationAsync("Contoso " + Guid.NewGuid(),
            (_admin.ObjectId, OrganizationRole.CustomerAdmin), (_user.ObjectId, OrganizationRole.CustomerUser));
        var item = await _factory.WithDbAsync(async db =>
        {
            foreach (var m in await db.OrganizationMemberships.Where(m => m.OrganizationId == org.Id).ToListAsync())
            {
                m.Email = m.UserObjectId == _admin.ObjectId ? "admin@contoso.test" : "user@contoso.test";
            }
            var category = new ProductCategory { Name = "Microsoft 365", Slug = "m365-" + Guid.NewGuid().ToString("N")[..8] };
            var item = new CatalogItem
            {
                Sku = "NOTIF-" + Guid.NewGuid().ToString("N")[..8],
                Name = "Microsoft 365 Business Basic",
                Category = category,
                Kind = CatalogItemKind.Microsoft365License,
                TermDuration = "P1M",
                BillingCycle = "monthly",
                CostUsd = 6m,
                DefaultMarginPercent = 20m,
                IsPublished = true,
                PublishToAllCustomers = true,
                MinQuantity = 1,
                MaxQuantity = 300,
            };
            db.CatalogItems.Add(item);
            await db.SaveChangesAsync();
            return item;
        });
        return (org, item);
    }

    private async Task<OrderDto> CreateOrderAsync(TestUser who, Guid orgId, Guid itemId)
    {
        var client = _factory.CreateClientAs(who);
        var order = (await (await client.PostAsync($"/api/v1/organizations/{orgId}/orders", null)).Content.ReadFromJsonAsync<OrderDto>(Json))!;
        var added = await client.PostAsJsonAsync($"/api/v1/organizations/{orgId}/orders/{order.Id}/lines", new AddOrderLineRequest(itemId, 2, null, null), Json);
        Assert.Equal(HttpStatusCode.OK, added.StatusCode);
        return (await added.Content.ReadFromJsonAsync<OrderDto>(Json))!;
    }

    private async Task<OrderDto> ActAsync(TestUser who, OrderDto order, string action, string? reason = null)
    {
        var response = await _factory.CreateClientAs(who).PostAsJsonAsync(
            $"/api/v1/organizations/{order.OrganizationId}/orders/{order.Id}/{action}", new OrderActionRequest(order.ConcurrencyStamp, reason, action == "submit"), Json);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<OrderDto>(Json))!;
    }

    private Task<List<OutboxMessage>> OutboxAsync(Guid orgId) =>
        _factory.WithDbAsync(db => db.OutboxMessages.AsNoTracking().Where(m => m.OrganizationId == orgId).OrderBy(m => m.OccurredAtMs).ToListAsync());

    [Fact]
    public async Task OrderWorkflow_EnqueuesEvents_AndDeliversThemToTheRightPeople()
    {
        var (org, item) = await SeedAsync();
        var order = await CreateOrderAsync(_user, org.Id, item.Id);
        order = await ActAsync(_user, order, "submit");
        order = await ActAsync(_admin, order, "customer-approval");
        await ActAsync(_operator, order, "partner-approval");

        Assert.Equal(["OrderNeedsCustomerApproval", "OrderSubmitted", "OrderApproved"], (await OutboxAsync(org.Id)).Select(m => m.Type));

        var email = new RecordingSender("email");
        var teams = new RecordingSender("teams", NotificationAudience.Partner);
        var result = await Dispatcher(TimeProvider.System, Options(), email, teams).ProcessDueAsync(default);

        Assert.Equal(3, result.Sent);
        Assert.All(await OutboxAsync(org.Id), m => Assert.Equal(OutboxStatus.Sent, m.Status));
        var approval = email.Deliveries.Single(d => d.Content.EventType == "OrderNeedsCustomerApproval");
        // The submitter is not asked to approve their own order.
        Assert.Equal(["admin@contoso.test"], approval.Recipients);
        Assert.Contains("espera tu aprobación", approval.Content.Subject);
        Assert.Equal($"https://portal.test/portal/orders/{order.Id}", approval.Content.ActionUrl);
        var submitted = email.Deliveries.Single(d => d.Content.EventType == "OrderSubmitted");
        Assert.Equal(["ops@partner.test"], submitted.Recipients);
        Assert.Equal(NotificationAudience.Partner, submitted.Content.Audience);
        Assert.Equal(["admin@contoso.test", "user@contoso.test"], email.Deliveries.Single(d => d.Content.EventType == "OrderApproved").Recipients.Order());
        // Teams is the partner's channel only.
        Assert.Equal(["OrderSubmitted"], teams.Deliveries.Select(d => d.Content.EventType));

        // Nothing left to send.
        Assert.Equal(new OutboxRunResult(0, 0, 0), await Dispatcher(TimeProvider.System, Options(), email, teams).ProcessDueAsync(default));
    }

    [Fact]
    public async Task RejectedChange_WritesNoEvent_BecauseTheOutboxSharesTheTransaction()
    {
        var (org, item) = await SeedAsync();
        var order = await CreateOrderAsync(_admin, org.Id, item.Id);
        var stale = order with { ConcurrencyStamp = Guid.NewGuid() };

        var response = await _factory.CreateClientAs(_admin).PostAsJsonAsync(
            $"/api/v1/organizations/{org.Id}/orders/{order.Id}/submit", new OrderActionRequest(stale.ConcurrencyStamp, null, true), Json);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Empty(await OutboxAsync(org.Id));
        // The admin's own submission goes straight to partner review, with the reason shown when rejected.
        order = await ActAsync(_admin, order, "submit");
        await ActAsync(_operator, order, "reject", "El cliente no tiene relación de revendedor");
        var types = (await OutboxAsync(org.Id)).Select(m => m.Type).ToList();
        Assert.Equal(["OrderSubmitted", "OrderRejected"], types);

        var email = new RecordingSender("email");
        await Dispatcher(TimeProvider.System, Options(), email).ProcessDueAsync(default);
        var rejected = email.Deliveries.Single(d => d.Content.EventType == "OrderRejected");
        Assert.Contains(rejected.Content.Facts, f => f is { Label: "Motivo", Value: "El cliente no tiene relación de revendedor" });
        Assert.StartsWith("Tu proveedor", rejected.Content.Summary);
    }

    [Fact]
    public async Task FailedDelivery_IsRetriedWithBackoff_ThenParked_AndDeliveredChannelsAreNotRepeated()
    {
        var org = await _factory.SeedOrganizationAsync("Retry " + Guid.NewGuid());
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        await _factory.WithDbAsync(db =>
        {
            db.OutboxMessages.Add(OutboxMessage.For(new OrderSubmitted(org.Id, Guid.NewGuid(), "O-RETRY-1", 10m), clock.Now, "corr-1"));
            return db.SaveChangesAsync();
        });
        var log = new RecordingSender("log");
        var teams = new RecordingSender("teams") { FailuresLeft = 10 };
        var dispatcher = Dispatcher(clock, Options(maxAttempts: 3), log, teams);

        Assert.Equal(new OutboxRunResult(0, 1, 0), await dispatcher.ProcessDueAsync(default));
        var message = (await OutboxAsync(org.Id)).Single();
        Assert.Equal((OutboxStatus.Pending, 1, "log"), (message.Status, message.Attempts, message.CompletedChannels));
        Assert.Contains("teams no disponible", message.LastError);
        Assert.Equal(clock.Now.AddSeconds(30).ToUnixTimeMilliseconds(), message.NextAttemptAtMs);

        // Not due yet.
        clock.Now = clock.Now.AddSeconds(29);
        Assert.Equal(new OutboxRunResult(0, 0, 0), await dispatcher.ProcessDueAsync(default));

        clock.Now = clock.Now.AddSeconds(2);
        Assert.Equal(new OutboxRunResult(0, 1, 0), await dispatcher.ProcessDueAsync(default));
        message = (await OutboxAsync(org.Id)).Single();
        Assert.Equal(clock.Now.AddSeconds(60).ToUnixTimeMilliseconds(), message.NextAttemptAtMs);

        clock.Now = clock.Now.AddMinutes(2);
        Assert.Equal(new OutboxRunResult(0, 0, 1), await dispatcher.ProcessDueAsync(default));
        message = (await OutboxAsync(org.Id)).Single();
        Assert.Equal((OutboxStatus.Failed, 3), (message.Status, message.Attempts));
        // The log channel delivered once; only the failing channel was retried.
        Assert.Single(log.Deliveries);
        Assert.Contains("O-RETRY-1", log.Deliveries[0].Content.Summary);
    }

    [Fact]
    public void RetryDelay_DoublesUpToTheMaximum()
    {
        var o = new OutboxWorkerOptions { BaseRetryDelay = TimeSpan.FromSeconds(30), MaxRetryDelay = TimeSpan.FromMinutes(5) };
        Assert.Equal([30, 60, 120, 240, 300, 300], Enumerable.Range(1, 6).Select(a => NotificationDispatcher.RetryDelay(a, o).TotalSeconds));
    }

    [Fact]
    public async Task IssuedStatement_RaisesEvent_AndAutomaticAccessRaisesNone()
    {
        var tenant = Guid.NewGuid();
        var org = await _factory.WithDbAsync(async db =>
        {
            var o = new Organization { Name = "Tailspin " + Guid.NewGuid(), CountryCode = "GT", PartnerCenterTenantId = tenant };
            db.Organizations.Add(o);
            await db.SaveChangesAsync();
            return o;
        });

        var me = await _factory.CreateClientAs(TestUser.FromCustomerTenant(tenant)).GetAsync("/api/v1/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);

        await _factory.WithDbAsync(async db =>
        {
            var invoice = new PartnerInvoice { InvoiceNumber = "G" + Random.Shared.Next(10_000_000, 99_999_999) };
            db.PartnerInvoices.Add(invoice);
            var statement = new CustomerStatement
            {
                OrganizationId = org.Id,
                PartnerInvoiceId = invoice.Id,
                Number = "EC-" + Guid.NewGuid().ToString("N")[..10],
                Currency = "USD",
                RevenueUsd = 1234.5m,
                Status = StatementStatus.Approved,
            };
            db.CustomerStatements.Add(statement);
            await db.SaveChangesAsync();
            statement.Status = StatementStatus.Issued;
            return await db.SaveChangesAsync();
        });

        var outbox = await OutboxAsync(org.Id);
        // ACCESS-AUTO-01: a Global Administrator entering automatically notifies nobody (no access requests any more).
        Assert.Equal(["StatementIssued"], outbox.Select(m => m.Type));
        var issued = Assert.IsType<StatementIssued>(NotificationEventTypes.Deserialize(outbox[0]));
        Assert.Equal(1234.5m, issued.TotalUsd);
        var content = NotificationTemplates.Render(issued, org.Name, Options());
        Assert.Contains("US$ 1,234.50", content.Facts.Single(f => f.Label == "Total").Value);
        Assert.Contains("estado de cuenta", content.Subject);
    }

    [Fact]
    public async Task SignIn_RemembersTheMembersNotificationAddress()
    {
        var org = await _factory.SeedOrganizationAsync("Email " + Guid.NewGuid(), (_admin.ObjectId, OrganizationRole.CustomerAdmin));

        Assert.Equal(HttpStatusCode.OK, (await _factory.CreateClientAs(_admin).GetAsync("/api/v1/me")).StatusCode);

        var email = await _factory.WithDbAsync(db => db.OrganizationMemberships.Where(m => m.OrganizationId == org.Id).Select(m => m.Email).SingleAsync());
        Assert.Equal("test.user@example.test", email);
    }

    [Fact]
    public void OnlyTheLogChannel_IsOnByDefault()
    {
        var channels = _factory.Services.GetRequiredService<NotificationChannels>();
        Assert.Equal(["log"], channels.Senders.Select(s => s.Channel));
    }

    private sealed class CapturingHandler(HttpStatusCode status) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add((request, request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct)));
            return new HttpResponseMessage(status) { Content = new StringContent("{\"error\":\"denied\"}") };
        }
    }

    private sealed class Factory(HttpMessageHandler handler, string? baseAddress) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false) { BaseAddress = baseAddress is null ? null : new Uri(baseAddress) };
    }

    private static readonly NotificationContent Sample = new(NotificationAudience.Partner, "OrderSubmitted", "Asunto <con> marcas",
        "Nuevo pedido para revisar", "Contoso envió el pedido O-1.", [new("Pedido", "O-1"), new("Organización", "Contoso & Co")],
        "Abrir aprobaciones", "https://portal.test/portal/admin/approvals");

    [Fact]
    public async Task GraphMailSender_PostsSendMail_FromTheConfiguredMailbox()
    {
        var handler = new CapturingHandler(HttpStatusCode.Accepted);
        var options = Microsoft.Extensions.Options.Options.Create(new NotificationOptions
        {
            Email = new EmailChannelOptions { Enabled = true, SenderUserId = "notificaciones@partner.test" },
        });
        var sender = new GraphMailSender(new Factory(handler, "https://graph.test/v1.0/"), options);

        await sender.SendAsync(Sample, ["a@contoso.test", "b@contoso.test"], default);
        await sender.SendAsync(Sample, [], default);

        var (request, body) = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://graph.test/v1.0/users/notificaciones%40partner.test/sendMail", request.RequestUri!.ToString());
        var json = JsonNode.Parse(body)!;
        Assert.Equal("Asunto <con> marcas", (string)json["message"]!["subject"]!);
        Assert.Equal("HTML", (string)json["message"]!["body"]!["contentType"]!);
        var html = (string)json["message"]!["body"]!["content"]!;
        Assert.Contains("Contoso &amp; Co", html);
        Assert.Contains("lang=\"es\"", html);
        Assert.Equal(["a@contoso.test", "b@contoso.test"], json["message"]!["toRecipients"]!.AsArray().Select(r => (string)r!["emailAddress"]!["address"]!));
        Assert.False((bool)json["saveToSentItems"]!);

        var failing = new GraphMailSender(new Factory(new CapturingHandler(HttpStatusCode.Forbidden), "https://graph.test/v1.0/"), options);
        var error = await Assert.ThrowsAsync<NotificationDeliveryException>(() => failing.SendAsync(Sample, ["a@contoso.test"], default));
        Assert.Contains("403", error.Message);
    }

    [Fact]
    public async Task TeamsWebhookSender_PostsAnAdaptiveCard_AndNeverLeaksTheUrl()
    {
        const string url = "https://example.webhook.office.test/workflows/abc?sig=secret";
        var handler = new CapturingHandler(HttpStatusCode.OK);
        var options = Microsoft.Extensions.Options.Options.Create(new NotificationOptions { Teams = new TeamsChannelOptions { Enabled = true, WebhookUrl = url } });
        var sender = new TeamsWebhookSender(new Factory(handler, null), options);

        Assert.False(sender.Handles(NotificationAudience.Customer));
        await sender.SendAsync(Sample, [], default);

        var (request, body) = Assert.Single(handler.Requests);
        Assert.Equal(url, request.RequestUri!.ToString());
        var json = JsonNode.Parse(body)!;
        var attachment = json["attachments"]![0]!;
        Assert.Equal("application/vnd.microsoft.card.adaptive", (string)attachment["contentType"]!);
        var card = attachment["content"]!;
        Assert.Equal("AdaptiveCard", (string)card["type"]!);
        Assert.Equal("Nuevo pedido para revisar", (string)card["body"]![0]!["text"]!);
        Assert.Equal("Contoso & Co", (string)card["body"]![2]!["facts"]![1]!["value"]!);
        Assert.Equal("Action.OpenUrl", (string)card["actions"]![0]!["type"]!);

        var failing = new TeamsWebhookSender(new Factory(new CapturingHandler(HttpStatusCode.BadRequest), null), options);
        var error = await Assert.ThrowsAsync<NotificationDeliveryException>(() => failing.SendAsync(Sample, [], default));
        Assert.DoesNotContain("secret", error.Message);
    }

    [Fact]
    public void EveryEvent_HasASpanishTemplate()
    {
        var org = Guid.NewGuid();
        INotificationEvent[] events =
        [
            new OrderNeedsCustomerApproval(org, Guid.NewGuid(), "O-1", 10m, null),
            new OrderSubmitted(org, Guid.NewGuid(), "O-1", 10m),
            new OrderApproved(org, Guid.NewGuid(), "O-1", null),
            new OrderRejected(org, Guid.NewGuid(), "O-1", "Sin relación de revendedor", false, null),
            new OrderProvisioningFinished(org, Guid.NewGuid(), "O-1", true, null),
            new OrderProvisioningFinished(org, Guid.NewGuid(), "O-1", false, null),
            new StatementIssued(org, Guid.NewGuid(), "EC-1", 5m),
        ];
        foreach (var evt in events)
        {
            var content = NotificationTemplates.Render(evt, "Contoso", new NotificationOptions());
            Assert.StartsWith("[CSP Commerce Hub] ", content.Subject);
            Assert.Null(content.ActionUrl); // no PortalBaseUrl configured
            Assert.NotEmpty(content.Facts);
            var roundTrip = NotificationEventTypes.Deserialize(OutboxMessage.For(evt, DateTimeOffset.UtcNow, null));
            Assert.Equal(evt, roundTrip);
        }
        Assert.Equal(NotificationAudience.Partner, NotificationTemplates.Render(events[5], "Contoso", new NotificationOptions()).Audience);
    }
}
