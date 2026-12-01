using System.Net;
using System.Net.Http.Json;
using CspCommerce.Api.Billing;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Marketplace;
using CspCommerce.Api.Notifications;
using CspCommerce.Api.PartnerCenter;
using CspCommerce.Api.Provisioning;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CspCommerce.Api.Tests;

/// <summary>
/// NOTIFY-EMAIL-01: every license action applied in Partner Center (purchase, increase, decrease, cancellation) is mailed
/// once to the customer's Global Administrators, from any origin, with retries that never touch the provisioning. Partner
/// Center is the simulator and the email service is <see cref="FakeEmailTransport"/>: nothing here reaches ACS.
/// </summary>
public sealed class NotifyEmailTests : IDisposable
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;

    private readonly Guid _tenant = Guid.NewGuid();
    private readonly TestUser _customerAdmin = TestUser.Customer();
    private readonly TestUser _secondAdmin = TestUser.Customer();
    private readonly TestUser _customerUser = TestUser.Customer();
    private readonly TestUser _operator = TestUser.Operator();
    private readonly SettableTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private ApiFactory _factory = null!;

    public void Dispose() => _factory?.Dispose();

    private void Create(bool emailEnabled = true, bool direct = false, string? allowlist = null, int maxAttempts = 8)
    {
        var settings = new Dictionary<string, string>
        {
            ["PartnerCenter:Writes:Mode"] = "Live",
            ["PartnerCenter:Writes:AutoProvision"] = "true",
            ["PartnerCenter:Writes:AutoProvisionEnabledAt"] = DateTimeOffset.UtcNow.AddDays(-1).ToString("O"),
            ["PartnerCenter:Writes:TenantAllowlist:0"] = _tenant.ToString(),
            ["PartnerCenter:Writes:PartnerOnRecordAttestationAccepted"] = "true",
            ["PartnerCenter:Writes:SelfServiceDirectExecution"] = direct.ToString(),
            ["Notifications:PortalBaseUrl"] = "https://portal.test",
            ["Notifications:Email:Enabled"] = emailEnabled.ToString(),
            ["Notifications:Email:Provider"] = "Acs",
            ["Notifications:Email:Sender"] = "DoNotReply@test.azurecomm.net",
            ["Notifications:Email:AcsEndpoint"] = "https://acs-test.unitedstates.communication.azure.com",
            ["Notifications:Worker:MaxAttempts"] = maxAttempts.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Branding:Name"] = "Tigo Business",
            ["Branding:TimeZone"] = "America/Bogota",
        };
        if (allowlist is not null)
        {
            settings["Notifications:Email:RecipientAllowlist:0"] = allowlist;
        }
        _factory = new ApiFactory { Settings = settings, Clock = _clock };
    }

    private sealed record Seeded(Guid OrgId, Guid SubscriptionId, Guid ItemId);

    /// <summary>
    /// A customer with a subscription of <paramref name="quantity"/> licenses. Global Administrators: the customer admin and,
    /// optionally, a second one (both with the email they signed in with); a customer admin without the role and a plain
    /// user never get the notice.
    /// </summary>
    private async Task<Seeded> SeedAsync(int quantity = 10, bool secondAdmin = false, bool globalAdmins = true)
    {
        var org = await _factory.SeedOrganizationAsync("Contoso " + Guid.NewGuid(),
            (_customerAdmin.ObjectId, OrganizationRole.CustomerAdmin), (_secondAdmin.ObjectId, OrganizationRole.CustomerAdmin),
            (_customerUser.ObjectId, OrganizationRole.CustomerUser));
        var until = DateTimeOffset.UtcNow.AddDays(5);
        var ids = await _factory.WithDbAsync(async db =>
        {
            (await db.Organizations.SingleAsync(x => x.Id == org.Id)).PartnerCenterTenantId = _tenant;
            foreach (var m in await db.OrganizationMemberships.Where(m => m.OrganizationId == org.Id).ToListAsync())
            {
                if (m.UserObjectId == _customerAdmin.ObjectId)
                {
                    (m.Email, m.IsGlobalAdmin) = ("ana.admin@contoso.test", globalAdmins);
                }
                else if (m.UserObjectId == _secondAdmin.ObjectId)
                {
                    (m.Email, m.IsGlobalAdmin) = ("BETO.ADMIN@contoso.test", secondAdmin && globalAdmins ? true : false);
                }
                else
                {
                    // A plain user is never a recipient, even with the flag set by mistake.
                    (m.Email, m.IsGlobalAdmin) = ("usuario@contoso.test", true);
                }
            }
            var item = new CatalogItem
            {
                Sku = "M365-BS-" + Guid.NewGuid().ToString("N")[..6],
                Name = "Microsoft 365 Business Standard",
                Category = new ProductCategory { Name = "M365", Slug = "m365-" + Guid.NewGuid().ToString("N")[..6] },
                Kind = CatalogItemKind.Microsoft365License,
                CostUsd = 10m,
                DefaultMarginPercent = 25m,
                IsPublished = true,
                TermDuration = "P1Y",
                BillingCycle = "monthly",
                MinQuantity = 1,
                MaxQuantity = 300,
                PartnerCenterProductId = "CFQ7TTC0LH18",
                PartnerCenterSkuId = "0001",
                PartnerCenterAvailabilityId = "CFQ7TTC0J1FV",
            };
            db.CatalogItems.Add(item);
            var sub = new CustomerSubscription
            {
                OrganizationId = org.Id,
                PartnerCenterSubscriptionId = "pc-sub-1",
                OfferId = "CFQ7TTC0LH18:0001:CFQ7TTC0J1FV",
                OfferName = "Microsoft 365 Business Standard",
                FriendlyName = "Microsoft 365 Business Standard",
                ProductType = "OnlineServicesNCE",
                TermDuration = "P1Y",
                BillingCycle = "monthly",
                Quantity = quantity,
                Status = "active",
                CancellationAllowedUntilDate = until,
                LastSyncedAt = DateTimeOffset.UtcNow.AddDays(-1),
            };
            db.CustomerSubscriptions.Add(sub);
            await db.SaveChangesAsync();
            return (sub.Id, item.Id);
        });
        _factory.PartnerCenter.SubscriptionResources["pc-sub-1"] = FakePartnerCenter.SubscriptionResource("pc-sub-1", quantity, until, (quantity, until));
        return new Seeded(org.Id, ids.Item1, ids.Item2);
    }

    private HttpClient As(TestUser user) => _factory.CreateClientAs(user);

    private async Task<OrderDto> RequestChangeAsync(Seeded seed, int newQuantity)
    {
        var response = await As(_customerAdmin).PostAsJsonAsync($"/api/v1/organizations/{seed.OrgId}/subscriptions/{seed.SubscriptionId}/quantity-change",
            new SubscriptionQuantityChangeRequest(newQuantity, AcceptPurchaseTerms: true), Json);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<OrderDto>(Json))!;
    }

    private async Task ApproveAsync(OrderDto order)
    {
        var approved = await As(_operator).PostAsJsonAsync($"/api/v1/organizations/{order.OrganizationId}/orders/{order.Id}/partner-approval",
            new OrderActionRequest(order.ConcurrencyStamp, null), Json);
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
    }

    private async Task<ProvisioningOperation> WaitForOperationAsync(Guid orderId)
    {
        for (var i = 0; i < 400; i++)
        {
            var op = await _factory.WithDbAsync(db => db.ProvisioningOperations.AsNoTracking().FirstOrDefaultAsync(p => p.OrderId == orderId));
            if (op is not null && op.Status is not (ProvisioningStatus.Pending or ProvisioningStatus.InProgress))
            {
                // The order leaves "Provisioning" in a save after the operation's.
                for (var j = 0; j < 200 && await _factory.WithDbAsync(db => db.Orders.AsNoTracking().AnyAsync(o => o.Id == orderId && o.Status == OrderStatus.Provisioning)); j++)
                {
                    await Task.Delay(50);
                }
                return op;
            }
            await Task.Delay(50);
        }
        throw new TimeoutException("Provisioning did not finish.");
    }

    private Task<List<LicenseActionNotification>> NotificationsAsync(Guid orgId) =>
        _factory.WithDbAsync(db => db.LicenseActionNotifications.AsNoTracking().Where(n => n.OrganizationId == orgId).ToListAsync());

    private Task<OutboxRunResult> DispatchAsync() =>
        _factory.Services.GetRequiredService<LicenseActionNotificationDispatcher>().ProcessDueAsync(default);

    // ---------------------------------------------------------------- one email per action, any origin

    [Fact]
    public async Task Increase_ApprovedByThePartner_IsMailedOnce_ToEveryGlobalAdmin_WithTheFacts()
    {
        Create();
        var seed = await SeedAsync(10, secondAdmin: true);
        var order = await RequestChangeAsync(seed, 12);
        await ApproveAsync(order);
        var op = await WaitForOperationAsync(order.Id);
        Assert.Equal(ProvisioningStatus.Succeeded, op.Status);

        var queued = Assert.Single(await NotificationsAsync(seed.OrgId));
        Assert.Equal((LicenseNotificationStatus.Pending, ChangeAction.Increase, 10, 12, op.Id, ProvisioningTrigger.AutoOnApproval),
            (queued.Status, queued.Action, queued.QuantityBefore, queued.QuantityAfter, queued.ProvisioningOperationId, queued.Trigger));

        Assert.Equal(1, (await DispatchAsync()).Sent);
        Assert.Equal(0, (await DispatchAsync()).Sent);
        var email = Assert.Single(_factory.Email.Sent);
        // Both Global Administrators (deduplicated, case-insensitive); never the admin without the role or a plain user.
        Assert.Equal(["ana.admin@contoso.test", "BETO.ADMIN@contoso.test"], email.To);
        Assert.Equal($"[Tigo Business] Aumento de licencias: Microsoft 365 Business Standard (orden {order.Number})", email.Subject);
        foreach (var body in new[] { email.Html, email.PlainText })
        {
            Assert.Contains("Microsoft 365 Business Standard", body);
            Assert.Contains("10 licencias", body);
            Assert.Contains("12 licencias", body);
            Assert.Contains("Test User (test.user@example.test)", body);
            Assert.Contains(order.Number, body);
            Assert.Contains($"https://portal.test/portal/orders/{order.Id}", body);
            Assert.Contains("America/Bogota", body);
            Assert.Contains("Aprovisionamiento automático tras la aprobación del proveedor", body);
            Assert.DoesNotContain("factura", body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(seed.OrgId.ToString(), body);
            Assert.DoesNotContain(op.Id.ToString(), body);
        }
        var sent = Assert.Single(await NotificationsAsync(seed.OrgId));
        Assert.Equal((LicenseNotificationStatus.Sent, 2, 1, (string?)null), (sent.Status, sent.RecipientCount, sent.Attempts, sent.ReasonCode));
    }

    [Fact]
    public async Task Decrease_ByDirectSelfService_AndCancellation_AreEachMailedOnce()
    {
        Create(direct: true);
        var seed = await SeedAsync(10);
        var decrease = await RequestChangeAsync(seed, 8);
        Assert.Equal(ProvisioningTrigger.SelfService, (await WaitForOperationAsync(decrease.Id)).Trigger);
        // The test clock is frozen: move it so each "Aplicado" row has its own timestamp and the order below is deterministic.
        _clock.Now = _clock.Now.AddMinutes(1);

        var response = await As(_customerAdmin).PostAsync($"/api/v1/organizations/{seed.OrgId}/subscriptions/{seed.SubscriptionId}/cancellation", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cancellation = (await response.Content.ReadFromJsonAsync<OrderDto>(Json))!;
        // QTY-REJECT-01: a cancellation always goes through the partner's approval (then automatic provisioning).
        await ApproveAsync(cancellation);
        Assert.Equal(ProvisioningStatus.Succeeded, (await WaitForOperationAsync(cancellation.Id)).Status);

        var rows = (await NotificationsAsync(seed.OrgId)).OrderBy(n => n.OccurredAtMs).ToList();
        Assert.Equal([ChangeAction.Decrease, ChangeAction.Cancellation], rows.Select(n => n.Action).ToArray());
        Assert.Equal((10, 8), (rows[0].QuantityBefore, rows[0].QuantityAfter));
        Assert.Equal((8, 0), (rows[1].QuantityBefore, rows[1].QuantityAfter));

        Assert.Equal(2, (await DispatchAsync()).Sent);
        var emails = _factory.Email.Sent.ToList();
        Assert.Equal(2, emails.Count);
        Assert.Contains(emails, e => e.Subject.StartsWith("[Tigo Business] Reducción de licencias:", StringComparison.Ordinal) && e.PlainText.Contains("Portal de autoservicio (ejecución directa)"));
        Assert.Contains(emails, e => e.Subject.StartsWith("[Tigo Business] Cancelación de la suscripción:", StringComparison.Ordinal) && e.PlainText.Contains("0 licencias (suscripción cancelada)")
            && e.PlainText.Contains("Aprovisionamiento automático tras la aprobación del proveedor") && e.PlainText.Contains("Realizada por: Test User"));
        Assert.All(emails, e => Assert.Equal(["ana.admin@contoso.test"], e.To));
    }

    [Fact]
    public async Task Purchase_IsMailedOnlyOnceMicrosoftShowsIt_AndOnceAfterThat()
    {
        Create();
        var seed = await SeedAsync(10);
        var customer = As(_customerAdmin);
        var draft = (await (await customer.PostAsync($"/api/v1/organizations/{seed.OrgId}/orders", null)).Content.ReadFromJsonAsync<OrderDto>(Json))!;
        draft = (await (await customer.PostAsJsonAsync($"/api/v1/organizations/{seed.OrgId}/orders/{draft.Id}/lines",
            new AddOrderLineRequest(seed.ItemId, 2, null, null), Json)).Content.ReadFromJsonAsync<OrderDto>(Json))!;
        var order = (await (await customer.PostAsJsonAsync($"/api/v1/organizations/{seed.OrgId}/orders/{draft.Id}/submit",
            new OrderActionRequest(draft.ConcurrencyStamp, null, true), Json)).Content.ReadFromJsonAsync<OrderDto>(Json))!;
        await ApproveAsync(order);
        var op = await WaitForOperationAsync(order.Id);

        // Microsoft does not list the new subscription yet: nothing is notified until the purchase is applied.
        Assert.NotNull(op.SourceCheckDueAtMs);
        Assert.Empty(await NotificationsAsync(seed.OrgId));

        var reconciler = _factory.Services.GetRequiredService<PendingChangesReconciler>();
        _factory.PartnerCenter.SubscriptionResources[op.PartnerCenterSubscriptionId!] =
            FakePartnerCenter.SubscriptionResource(op.PartnerCenterSubscriptionId!, 2, DateTimeOffset.UtcNow.AddDays(7));
        _clock.Now = _clock.Now.AddSeconds(31);
        Assert.Equal(1, await reconciler.RunOnceAsync(default));
        // A second confirmation of the same operation (another process, a sync) adds neither a row nor an email.
        await _factory.WithDbAsync(async db =>
        {
            var tracked = await db.ProvisioningOperations.SingleAsync(p => p.Id == op.Id);
            var line = await db.OrderLines.SingleAsync(l => l.Id == op.OrderLineId);
            Assert.Null(await ChangeLog.AddAppliedAsync(db, tracked, line, null, ChangeSource.PartnerCenterSync, DateTimeOffset.UtcNow, default));
            await db.SaveChangesAsync();
            return 0;
        });

        var row = Assert.Single(await NotificationsAsync(seed.OrgId));
        Assert.Equal((ChangeAction.Purchase, 0, 2), (row.Action, row.QuantityBefore, row.QuantityAfter));
        Assert.Equal(1, (await DispatchAsync()).Sent);
        var email = Assert.Single(_factory.Email.Sent);
        Assert.StartsWith("[Tigo Business] Compra nueva: Microsoft 365 Business Standard", email.Subject, StringComparison.Ordinal);
        Assert.Contains("Cantidad anterior: 0 licencias", email.PlainText);
        Assert.Contains("Cantidad nueva: 2 licencias", email.PlainText);
    }

    [Fact]
    public async Task OnePerOperation_IsEnforcedByTheDatabase()
    {
        Create();
        var seed = await SeedAsync(10);
        var operationId = Guid.NewGuid();
        LicenseActionNotification Row() => new()
        {
            OrganizationId = seed.OrgId,
            ProvisioningOperationId = operationId,
            OrderId = Guid.NewGuid(),
            Action = ChangeAction.Increase,
            OccurredAt = DateTimeOffset.UtcNow,
        };
        await _factory.WithDbAsync(async db => { db.LicenseActionNotifications.Add(Row()); return await db.SaveChangesAsync(); });
        await Assert.ThrowsAsync<DbUpdateException>(() => _factory.WithDbAsync(async db => { db.LicenseActionNotifications.Add(Row()); return await db.SaveChangesAsync(); }));
    }

    // ---------------------------------------------------------------- skipped, failed, switched off

    [Fact]
    public async Task WithoutGlobalAdmins_NothingIsSent_AndTheReasonIsRecorded()
    {
        Create();
        var seed = await SeedAsync(10, globalAdmins: false);
        var order = await RequestChangeAsync(seed, 12);
        await ApproveAsync(order);
        await WaitForOperationAsync(order.Id);

        await DispatchAsync();
        Assert.Empty(_factory.Email.Sent);
        Assert.Equal(0, _factory.Email.Attempts);
        var row = Assert.Single(await NotificationsAsync(seed.OrgId));
        Assert.Equal((LicenseNotificationStatus.Skipped, LicenseNotificationReasons.NoGlobalAdmins), (row.Status, row.ReasonCode));
    }

    [Fact]
    public async Task EmailSwitchedOff_SendsNothing_AndMarksTheNoticeSkipped()
    {
        Create(emailEnabled: false);
        var seed = await SeedAsync(10, secondAdmin: true);
        var order = await RequestChangeAsync(seed, 12);
        await ApproveAsync(order);
        await WaitForOperationAsync(order.Id);

        await DispatchAsync();
        await DispatchAsync();
        Assert.Equal(0, _factory.Email.Attempts);
        var row = Assert.Single(await NotificationsAsync(seed.OrgId));
        Assert.Equal((LicenseNotificationStatus.Skipped, LicenseNotificationReasons.EmailDisabled), (row.Status, row.ReasonCode));
    }

    [Fact]
    public async Task RecipientAllowlist_LimitsWhoGetsTheEmail()
    {
        Create(allowlist: "beto.admin@contoso.test");
        var seed = await SeedAsync(10, secondAdmin: true);
        var order = await RequestChangeAsync(seed, 12);
        await ApproveAsync(order);
        await WaitForOperationAsync(order.Id);

        await DispatchAsync();
        Assert.Equal(["BETO.ADMIN@contoso.test"], Assert.Single(_factory.Email.Sent).To);
    }

    [Fact]
    public async Task SendFailure_IsRetriedWithBackoff_ThenParked_WithoutTouchingTheProvisioning()
    {
        Create(maxAttempts: 2);
        var seed = await SeedAsync(10);
        _factory.Email.FailuresLeft = 5;
        var order = await RequestChangeAsync(seed, 12);
        await ApproveAsync(order);
        var op = await WaitForOperationAsync(order.Id);

        Assert.Equal(1, (await DispatchAsync()).Retried);
        var retrying = Assert.Single(await NotificationsAsync(seed.OrgId));
        Assert.Equal((LicenseNotificationStatus.Pending, 1), (retrying.Status, retrying.Attempts));
        Assert.Contains("503", retrying.LastError);
        Assert.Equal(_clock.Now.AddSeconds(30).ToUnixTimeMilliseconds(), retrying.NextAttemptAtMs);
        Assert.Equal(0, (await DispatchAsync()).Retried); // not due yet

        _clock.Now = _clock.Now.AddSeconds(31);
        Assert.Equal(1, (await DispatchAsync()).Failed);
        var parked = Assert.Single(await NotificationsAsync(seed.OrgId));
        Assert.Equal((LicenseNotificationStatus.Failed, LicenseNotificationReasons.SendFailed, 2), (parked.Status, parked.ReasonCode, parked.Attempts));
        Assert.Empty(_factory.Email.Sent);

        // The change in Partner Center stands, whatever happened to its email.
        var settled = await _factory.WithDbAsync(db => db.ProvisioningOperations.AsNoTracking().SingleAsync(p => p.Id == op.Id));
        Assert.Equal(ProvisioningStatus.Succeeded, settled.Status);
        Assert.Equal(OrderStatus.Provisioned, (await _factory.WithDbAsync(db => db.Orders.AsNoTracking().SingleAsync(o => o.Id == order.Id))).Status);
        Assert.Equal(12, (await _factory.WithDbAsync(db => db.CustomerSubscriptions.AsNoTracking().SingleAsync(s => s.Id == seed.SubscriptionId))).Quantity);
    }

    [Fact]
    public async Task SendFailure_ThenSuccess_SendsExactlyOnce()
    {
        Create();
        var seed = await SeedAsync(10);
        _factory.Email.FailuresLeft = 1;
        var order = await RequestChangeAsync(seed, 12);
        await ApproveAsync(order);
        await WaitForOperationAsync(order.Id);

        await DispatchAsync();
        _clock.Now = _clock.Now.AddMinutes(5);
        Assert.Equal(1, (await DispatchAsync()).Sent);
        _clock.Now = _clock.Now.AddHours(2);
        await DispatchAsync();
        Assert.Single(_factory.Email.Sent);
        Assert.Equal(2, _factory.Email.Attempts);
        var row = Assert.Single(await NotificationsAsync(seed.OrgId));
        Assert.Equal((LicenseNotificationStatus.Sent, 2, (string?)null), (row.Status, row.Attempts, row.LastError));
    }

    // ---------------------------------------------------------------- the partner's console

    [Fact]
    public async Task OrderNotifications_AreShownToPartnerStaff_Only()
    {
        Create();
        var seed = await SeedAsync(10);
        var order = await RequestChangeAsync(seed, 12);
        await ApproveAsync(order);
        await WaitForOperationAsync(order.Id);
        await DispatchAsync();

        var url = $"/api/v1/organizations/{seed.OrgId}/orders/{order.Id}/license-notifications";
        var list = (await As(_operator).GetFromJsonAsync<List<LicenseActionNotificationDto>>(url, Json))!;
        var item = Assert.Single(list);
        Assert.Equal((LicenseNotificationStatus.Sent, ChangeAction.Increase, 1), (item.Status, item.Action, item.RecipientCount));
        Assert.Equal(HttpStatusCode.Forbidden, (await As(_customerAdmin).GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await As(_operator).GetAsync($"/api/v1/organizations/{seed.OrgId}/orders/{Guid.NewGuid()}/license-notifications")).StatusCode);
    }

    // ---------------------------------------------------------------- template and options

    [Fact]
    public void Template_IsFormalSpanish_EncodesValues_AndShowsThePartnerInsteadOfItsStaff()
    {
        var n = new LicenseActionNotification
        {
            OrganizationId = Guid.NewGuid(),
            OrderId = Guid.NewGuid(),
            OrderNumber = "ORD-2026-0042",
            Action = ChangeAction.Decrease,
            Trigger = ProvisioningTrigger.Manual,
            ProductName = "Plan <b>Exchange</b> & más",
            QuantityBefore = 5,
            QuantityAfter = 1,
            ActorName = "Operadora Interna",
            ActorUpn = "operadora@partner.test",
            ActorRole = ChangeActorRole.Operator,
            OccurredAt = new DateTimeOffset(2026, 11, 30, 20, 5, 0, TimeSpan.Zero),
        };
        var email = LicenseActionEmail.Render(n, "Contoso S.A.", new NotificationOptions { PortalBaseUrl = "https://portal.test/" },
            new BrandingOptions { Name = "Tigo Business", TimeZone = "America/Bogota", PrimaryColor = "#00377B" });

        Assert.Equal("[Tigo Business] Reducción de licencias: Plan <b>Exchange</b> & más (orden ORD-2026-0042)", email.Subject);
        Assert.Contains("Plan &lt;b&gt;Exchange&lt;/b&gt; &amp; más", email.Html);
        // UTF-8 email: accents and the minus sign stay readable, only markup characters are escaped.
        Assert.Contains("Reducción de licencias", email.Html);
        Assert.Contains("(UTC−05:00, America/Bogota)", email.Html);
        Assert.DoesNotContain("<b>Exchange</b>", email.Html);
        Assert.Contains("30/11/2026 15:05 (UTC−05:00, America/Bogota)", email.PlainText);
        Assert.Contains("Cantidad nueva: 1 licencia\n", email.PlainText);
        Assert.Contains("Realizada por: Tigo Business (su proveedor)", email.PlainText);
        Assert.Contains("Origen: Aprobación del proveedor", email.PlainText);
        Assert.DoesNotContain("Operadora Interna", email.PlainText);
        Assert.DoesNotContain("operadora@partner.test", email.Html);
        Assert.Contains("Le informamos", email.PlainText);
        Assert.Contains("Administrador global", email.PlainText);
        Assert.Contains($"https://portal.test/portal/orders/{n.OrderId}", email.Html);
        Assert.Contains("#00377B", email.Html);
        Assert.DoesNotContain("factura", email.Html, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("", "ana@contoso.test", true)]
    [InlineData("ana@contoso.test", "ANA@contoso.test", true)]
    [InlineData("ana@contoso.test", "beto@contoso.test", false)]
    [InlineData("@contoso.test", "beto@contoso.test", true)]
    [InlineData("@contoso.test", "beto@fabrikam.test", false)]
    public void RecipientAllowlist_MatchesAddressesAndDomains(string entry, string address, bool allowed)
    {
        var options = new EmailChannelOptions { RecipientAllowlist = string.IsNullOrEmpty(entry) ? [] : [entry] };
        Assert.Equal(allowed, options.Allows(address));
    }
}
