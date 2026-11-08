using System.Net;
using System.Net.Http.Json;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Notifications;
using CspCommerce.Api.Security;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Tests;

/// <summary>Diagnóstico UX-11 (backend): the "Solicitar acceso" form, with requests that may have no organization yet.</summary>
public sealed class AccessRequestFormTests : IDisposable
{
    private const string Url = "/api/v1/me/access-request";
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;
    private readonly ApiFactory _factory = new() { Settings = new() { ["RateLimiting:AccessRequestPerHour"] = "4" } };
    private readonly Guid _tenant = Guid.NewGuid();

    public void Dispose() => _factory.Dispose();

    private Task<Organization> SeedTenantOrganizationAsync(string name = "Contoso Guatemala") => _factory.WithDbAsync(async db =>
    {
        var org = new Organization { Name = name, CountryCode = "GT", PartnerCenterTenantId = _tenant };
        db.Organizations.Add(org);
        await db.SaveChangesAsync();
        return org;
    });

    private Task<List<OutboxMessage>> AccessRequestedOutboxAsync() =>
        _factory.WithDbAsync(db => db.OutboxMessages.Where(m => m.Type == nameof(AccessRequested)).OrderBy(m => m.OccurredAtMs).ToListAsync());

    [Fact]
    public async Task UserWithoutOrganization_SendsTheForm_Idempotently_AndThePartnerSeesItUnassigned()
    {
        var stranger = TestUser.FromCustomerTenant(Guid.NewGuid()); // a tenant that is not a customer yet
        var client = _factory.CreateClientAs(stranger);

        var first = await client.PostAsJsonAsync(Url, new CreateAccessRequest("  Fabrikam   S.A.  ", "Soy de TI.\r\nNecesito licencias."), Json);
        var second = await client.PostAsJsonAsync(Url, new CreateAccessRequest("Fabrikam S.A.", "Soy de TI.\nNecesito licencias."), Json);
        var me = await client.GetFromJsonAsync<MeDto>("/api/v1/me", Json);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var created = (await first.Content.ReadFromJsonAsync<MyAccessRequestDto>(Json))!;
        var repeated = (await second.Content.ReadFromJsonAsync<MyAccessRequestDto>(Json))!;
        Assert.Equal(created.Id, repeated.Id);
        Assert.Null(created.OrganizationId);
        Assert.Equal(("Fabrikam S.A.", "Fabrikam S.A.", "Soy de TI.\nNecesito licencias."), (created.OrganizationName, created.RequestedCompanyName, created.Message));
        Assert.Equal(created.Id, me!.AccessRequest!.Id);
        Assert.Equal(AccessRequestStatus.Pending, me.AccessRequest.Status);
        Assert.Equal(1, await _factory.WithDbAsync(db => db.AccessRequests.CountAsync()));

        // One notification for the partner (the identical resend changes nothing), with no organization.
        var outbox = Assert.Single(await AccessRequestedOutboxAsync());
        Assert.Null(outbox.OrganizationId);
        var evt = Assert.IsType<AccessRequested>(NotificationEventTypes.Deserialize(outbox));
        Assert.Equal((null, created.Id, "Fabrikam S.A."), (evt.OrganizationId, evt.AccessRequestId, evt.RequestedCompanyName));
        var content = NotificationTemplates.Render(evt, NotificationTemplates.NoOrganization, new NotificationOptions { BrandName = "Hub" });
        Assert.Equal("[Hub] Solicitud de acceso de Fabrikam S.A.", content.Subject);
        Assert.Contains(content.Facts, f => f.Label == "Empresa indicada" && f.Value == "Fabrikam S.A.");
        Assert.Contains(content.Facts, f => f.Label == "Organización" && f.Value == NotificationTemplates.NoOrganization);

        // Audited with the actor.
        var audits = await _factory.WithDbAsync(db => db.AuditEntries.Where(a => a.EntityType == nameof(AccessRequest) && a.EntityId == created.Id).ToListAsync());
        Assert.Contains(audits, a => a.Action == "Created" && a.ActorObjectId == stranger.ObjectId);

        // The partner console lists it without organization, with what the user wrote.
        var op = _factory.CreateClientAs(TestUser.Operator());
        var listed = Assert.Single((await op.GetFromJsonAsync<List<AccessRequestDto>>("/api/v1/access-requests", Json))!);
        Assert.Equal((created.Id, (Guid?)null, (string?)null, "Fabrikam S.A.", "Soy de TI.\nNecesito licencias."),
            (listed.Id, listed.OrganizationId, listed.OrganizationName, listed.RequestedCompanyName, listed.Message));
        Assert.Single((await op.GetFromJsonAsync<List<AccessRequestDto>>("/api/v1/access-requests?unassigned=true", Json))!);
        Assert.Empty((await op.GetFromJsonAsync<List<AccessRequestDto>>("/api/v1/access-requests?unassigned=false", Json))!);
    }

    [Fact]
    public async Task EditingThePendingRequest_UpdatesIt_AndAuditsTheChange()
    {
        var user = TestUser.FromCustomerTenant(Guid.NewGuid());
        var client = _factory.CreateClientAs(user);
        var created = (await (await client.PostAsJsonAsync(Url, new CreateAccessRequest("Fabrikam", null), Json)).Content.ReadFromJsonAsync<MyAccessRequestDto>(Json))!;

        var edited = await client.PostAsJsonAsync(Url, new CreateAccessRequest("Fabrikam Guatemala", "Área de compras"), Json);

        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        var dto = (await edited.Content.ReadFromJsonAsync<MyAccessRequestDto>(Json))!;
        Assert.Equal((created.Id, "Fabrikam Guatemala", "Área de compras"), (dto.Id, dto.RequestedCompanyName, dto.Message));
        var update = await _factory.WithDbAsync(db => db.AuditEntries.SingleAsync(a => a.EntityId == created.Id && a.Action == "Updated"));
        Assert.Contains(nameof(AccessRequest.RequestedCompanyName), update.ChangedProperties);
        Assert.Single(await AccessRequestedOutboxAsync()); // still pending: the partner is not notified twice
    }

    [Fact]
    public async Task CustomerTenantUser_IsMatchedToTheirOrganization_AndJoinsTheAutomaticRequest()
    {
        var org = await SeedTenantOrganizationAsync();
        var user = TestUser.FromCustomerTenant(_tenant);
        var client = _factory.CreateClientAs(user);

        var automatic = await client.GetFromJsonAsync<MeDto>("/api/v1/me", Json); // opens the request on its own
        var form = await client.PostAsJsonAsync(Url, new CreateAccessRequest("Contoso", "Soy el administrador."), Json);

        Assert.Equal(HttpStatusCode.OK, form.StatusCode);
        var dto = (await form.Content.ReadFromJsonAsync<MyAccessRequestDto>(Json))!;
        Assert.Equal((automatic!.AccessRequest!.Id, (Guid?)org.Id, "Contoso Guatemala", "Contoso"), (dto.Id, dto.OrganizationId, dto.OrganizationName, dto.RequestedCompanyName));
        Assert.Equal(1, await _factory.WithDbAsync(db => db.AccessRequests.CountAsync()));
        Assert.Equal(org.Id, Assert.Single(await AccessRequestedOutboxAsync()).OrganizationId);
    }

    [Fact]
    public async Task ApprovingAnUnassignedRequest_RequiresAnOrganizationOfTheUsersTenant()
    {
        var org = await SeedTenantOrganizationAsync();
        var otherTenantOrg = await _factory.SeedOrganizationAsync("Northwind");
        await _factory.WithDbAsync(async db =>
        {
            (await db.Organizations.FindAsync(otherTenantOrg.Id))!.PartnerCenterTenantId = Guid.NewGuid();
            return await db.SaveChangesAsync();
        });
        // Asked before the tenant's organization existed, so it has none.
        var user = TestUser.FromCustomerTenant(_tenant);
        var request = await _factory.WithDbAsync(async db =>
        {
            var r = new AccessRequest { UserObjectId = user.ObjectId, TenantId = _tenant, RequestedCompanyName = "Contoso" };
            db.AccessRequests.Add(r);
            await db.SaveChangesAsync();
            return r;
        });
        var op = _factory.CreateClientAs(TestUser.Operator());
        var approve = $"/api/v1/access-requests/{request.Id}/approve";

        var withoutOrg = await op.PostAsJsonAsync(approve, new DecideAccessRequest(OrganizationRole.CustomerUser), Json);
        var wrongTenant = await op.PostAsJsonAsync(approve, new DecideAccessRequest(OrganizationRole.CustomerUser, otherTenantOrg.Id), Json);
        var missing = await op.PostAsJsonAsync(approve, new DecideAccessRequest(OrganizationRole.CustomerUser, Guid.NewGuid()), Json);
        var ok = await op.PostAsJsonAsync(approve, new DecideAccessRequest(OrganizationRole.CustomerUser, org.Id), Json);

        Assert.Equal(HttpStatusCode.BadRequest, withoutOrg.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, wrongTenant.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, ok.StatusCode);
        var me = await _factory.CreateClientAs(user).GetFromJsonAsync<MeDto>("/api/v1/me", Json);
        Assert.Equal([(org.Id, OrganizationRole.CustomerUser)], me!.Organizations.Select(o => (o.Id, o.Role)));
        Assert.Equal(org.Id, await _factory.WithDbAsync(db => db.AccessRequests.Where(r => r.Id == request.Id).Select(r => r.OrganizationId).SingleAsync()));

        // Once member, the form is refused.
        var after = await _factory.CreateClientAs(user).PostAsJsonAsync(Url, new CreateAccessRequest("Contoso", null), Json);
        Assert.Equal(HttpStatusCode.Conflict, after.StatusCode);
    }

    [Fact]
    public async Task HomeTenantUser_CanBeAssignedAnyOrganization()
    {
        var org = await _factory.SeedOrganizationAsync("Cliente sin tenant");
        var guest = TestUser.Customer(); // partner tenant, no partner role, no membership
        var created = (await (await _factory.CreateClientAs(guest).PostAsJsonAsync(Url, new CreateAccessRequest("Cliente sin tenant", null), Json))
            .Content.ReadFromJsonAsync<MyAccessRequestDto>(Json))!;

        var ok = await _factory.CreateClientAs(TestUser.Operator())
            .PostAsJsonAsync($"/api/v1/access-requests/{created.Id}/approve", new DecideAccessRequest(OrganizationRole.CustomerAdmin, org.Id), Json);

        Assert.Null(created.OrganizationId);
        Assert.Equal(HttpStatusCode.NoContent, ok.StatusCode);
        var me = await _factory.CreateClientAs(guest).GetFromJsonAsync<MeDto>("/api/v1/me", Json);
        Assert.Equal([org.Id], me!.Organizations.Select(o => o.Id));
    }

    [Fact]
    public async Task RejectedRequest_CanBeSentAgain_AndNotifiesAgain()
    {
        var user = TestUser.FromCustomerTenant(Guid.NewGuid());
        var client = _factory.CreateClientAs(user);
        var created = (await (await client.PostAsJsonAsync(Url, new CreateAccessRequest("Fabrikam", null), Json)).Content.ReadFromJsonAsync<MyAccessRequestDto>(Json))!;
        Assert.Equal(HttpStatusCode.NoContent, (await _factory.CreateClientAs(TestUser.Operator()).PostAsync($"/api/v1/access-requests/{created.Id}/reject", null)).StatusCode);

        var again = await client.PostAsJsonAsync(Url, new CreateAccessRequest("Fabrikam", "Me equivoqué de empresa antes."), Json);

        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        var dto = (await again.Content.ReadFromJsonAsync<MyAccessRequestDto>(Json))!;
        Assert.Equal((created.Id, AccessRequestStatus.Pending), (dto.Id, dto.Status));
        Assert.Equal(2, (await AccessRequestedOutboxAsync()).Count);
    }

    [Theory]
    [InlineData(null, null, "companyName")]
    [InlineData("   ", null, "companyName")]
    [InlineData("A", null, "companyName")]
    [InlineData("long-company", null, "companyName")]
    [InlineData("Fabrikam", "long-message", "message")]
    public async Task Form_IsValidated_InSpanish(string? company, string? message, string field)
    {
        company = company == "long-company" ? new string('x', AccessRequest.CompanyNameMaxLength + 1) : company;
        message = message == "long-message" ? new string('x', AccessRequest.MessageMaxLength + 1) : message;

        var response = await _factory.CreateClientAs(TestUser.FromCustomerTenant(Guid.NewGuid())).PostAsJsonAsync(Url, new CreateAccessRequest(company, message), Json);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<Microsoft.AspNetCore.Mvc.ValidationProblemDetails>(Json);
        Assert.Contains(field, problem!.Errors.Keys);
        Assert.Matches("empresa|mensaje", string.Join(" ", problem.Errors[field]));
        Assert.Equal(0, await _factory.WithDbAsync(db => db.AccessRequests.CountAsync()));
    }

    [Fact]
    public async Task PartnerStaff_Anonymous_AndCallersWithoutTenant_AreRefused()
    {
        Assert.Equal(HttpStatusCode.Conflict, (await _factory.CreateClientAs(TestUser.Operator()).PostAsJsonAsync(Url, new CreateAccessRequest("Partner", null), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().PostAsJsonAsync(Url, new CreateAccessRequest("Nadie", null), Json)).StatusCode);
        var noTenant = _factory.CreateClientAs(TestUser.Customer());
        noTenant.DefaultRequestHeaders.Add(TestAuthHandler.NoTenantHeader, "1");
        Assert.Equal(HttpStatusCode.Forbidden, (await noTenant.PostAsJsonAsync(Url, new CreateAccessRequest("Sin tid", null), Json)).StatusCode);
        Assert.Equal(0, await _factory.WithDbAsync(db => db.AccessRequests.CountAsync()));
    }

    [Fact]
    public async Task Form_IsRateLimitedPerUser()
    {
        var client = _factory.CreateClientAs(TestUser.FromCustomerTenant(Guid.NewGuid()));
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 5; i++)
        {
            statuses.Add((await client.PostAsJsonAsync(Url, new CreateAccessRequest($"Fabrikam {i}", null), Json)).StatusCode);
        }
        var otherUser = await _factory.CreateClientAs(TestUser.FromCustomerTenant(Guid.NewGuid())).PostAsJsonAsync(Url, new CreateAccessRequest("Otra", null), Json);

        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests], statuses);
        Assert.Equal(HttpStatusCode.Created, otherUser.StatusCode);
    }

    [Fact]
    public async Task ConcurrentSends_CreateASingleRequest()
    {
        var user = TestUser.FromCustomerTenant(Guid.NewGuid());
        var responses = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ =>
            _factory.CreateClientAs(user).PostAsJsonAsync(Url, new CreateAccessRequest("Fabrikam", null), Json)));

        Assert.All(responses, r => Assert.True(r.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, r.StatusCode.ToString()));
        var ids = await Task.WhenAll(responses.Select(async r => (await r.Content.ReadFromJsonAsync<MyAccessRequestDto>(Json))!.Id));
        Assert.Single(ids.Distinct());
        Assert.Equal(1, await _factory.WithDbAsync(db => db.AccessRequests.CountAsync()));
    }

    [Fact]
    public void UserText_IsCleaned()
    {
        Assert.Equal("Fabrikam S.A.", MeEndpoints.CleanLine(" Fabrikam\t\r\n  S.A.\u0007 "));
        Assert.Null(MeEndpoints.CleanLine("  \n "));
        Assert.Equal("Hola\nmundo", MeEndpoints.CleanText("  Hola\r\nmundo\u0000 "));
    }
}
