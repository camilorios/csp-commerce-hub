using System.Net;
using System.Net.Http.Json;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Organizations;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Tests;

public class OrganizationSecurityTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;

    [Fact]
    public async Task Anonymous_IsRejected()
    {
        var response = await factory.CreateClient().GetAsync("/api/v1/organizations");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Customer_SeesOnlyOwnOrganization()
    {
        var alice = TestUser.Customer();
        var bob = TestUser.Customer();
        var orgA = await factory.SeedOrganizationAsync("Iso A " + Guid.NewGuid(), (alice.ObjectId, OrganizationRole.CustomerAdmin));
        var orgB = await factory.SeedOrganizationAsync("Iso B " + Guid.NewGuid(), (bob.ObjectId, OrganizationRole.CustomerUser));
        var client = factory.CreateClientAs(alice);

        var list = await client.GetFromJsonAsync<PagedResult<OrganizationDto>>("/api/v1/organizations?pageSize=100", Json);
        var own = await client.GetAsync($"/api/v1/organizations/{orgA.Id}");
        var other = await client.GetAsync($"/api/v1/organizations/{orgB.Id}");

        Assert.NotNull(list);
        Assert.Equal([orgA.Id], list.Items.Select(o => o.Id));
        Assert.Equal(1, list.TotalCount);
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        // Another tenant's organization is indistinguishable from a missing one.
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
    }

    [Fact]
    public async Task PartnerStaff_SeesAllOrganizations()
    {
        var orgA = await factory.SeedOrganizationAsync("Staff A " + Guid.NewGuid());
        var orgB = await factory.SeedOrganizationAsync("Staff B " + Guid.NewGuid());

        var list = await factory.CreateClientAs(TestUser.Finance())
            .GetFromJsonAsync<PagedResult<OrganizationDto>>("/api/v1/organizations?pageSize=100", Json);

        Assert.NotNull(list);
        Assert.Contains(list.Items, o => o.Id == orgA.Id);
        Assert.Contains(list.Items, o => o.Id == orgB.Id);
    }

    [Theory]
    [InlineData("customer")]
    [InlineData("finance")]
    public async Task NonManagers_CannotCreateOrganizations(string who)
    {
        var user = who == "customer" ? TestUser.Customer() : TestUser.Finance();

        var response = await factory.CreateClientAs(user)
            .PostAsJsonAsync("/api/v1/organizations", new CreateOrganizationRequest("Contoso", "CO", null), Json);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Operator_CreatesOrganization_AndAuditIsRecorded()
    {
        var op = TestUser.Operator();
        var client = factory.CreateClientAs(op);

        var response = await client.PostAsJsonAsync("/api/v1/organizations",
            new CreateOrganizationRequest("  Contoso Colombia SAS  ", "co", Guid.NewGuid()), Json);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await response.Content.ReadFromJsonAsync<OrganizationDto>(Json);
        Assert.NotNull(created);
        Assert.Equal("Contoso Colombia SAS", created.Name);
        Assert.Equal("CO", created.CountryCode);

        var audit = await factory.WithDbAsync(db => db.AuditEntries.SingleAsync(a => a.EntityId == created.Id));
        Assert.Equal("Created", audit.Action);
        Assert.Equal(op.ObjectId, audit.ActorObjectId);
        Assert.False(string.IsNullOrEmpty(audit.CorrelationId));
    }

    [Theory]
    [InlineData("", "CO")]
    [InlineData("X", "CO")]
    [InlineData("Valid name", "COL")]
    [InlineData("Valid name", "1A")]
    [InlineData(null, "CO")]
    public async Task Create_RejectsInvalidInput(string? name, string countryCode)
    {
        var response = await factory.CreateClientAs(TestUser.Operator())
            .PostAsJsonAsync("/api/v1/organizations", new CreateOrganizationRequest(name, countryCode, null), Json);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Create_RejectsDuplicatePartnerCenterTenant()
    {
        var client = factory.CreateClientAs(TestUser.Operator());
        var tenantId = Guid.NewGuid();

        var first = await client.PostAsJsonAsync("/api/v1/organizations", new CreateOrganizationRequest("Dup One", "CO", tenantId), Json);
        var second = await client.PostAsJsonAsync("/api/v1/organizations", new CreateOrganizationRequest("Dup Two", "CO", tenantId), Json);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
    }

    [Fact]
    public async Task Update_WithStaleConcurrencyStamp_ReturnsConflict()
    {
        var org = await factory.SeedOrganizationAsync("Concurrency " + Guid.NewGuid());
        var client = factory.CreateClientAs(TestUser.Operator());

        var ok = await client.PutAsJsonAsync($"/api/v1/organizations/{org.Id}",
            new UpdateOrganizationRequest("Renamed once", null, null, org.ConcurrencyStamp), Json);
        var stale = await client.PutAsJsonAsync($"/api/v1/organizations/{org.Id}",
            new UpdateOrganizationRequest("Renamed twice", null, null, org.ConcurrencyStamp), Json);

        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var audit = await factory.WithDbAsync(db => db.AuditEntries.SingleAsync(a => a.EntityId == org.Id && a.Action == "Updated"));
        Assert.Equal("Name", audit.ChangedProperties);
    }

    [Fact]
    public async Task CustomerAdmin_CannotModifyOwnOrganization()
    {
        var alice = TestUser.Customer();
        var org = await factory.SeedOrganizationAsync("Own " + Guid.NewGuid(), (alice.ObjectId, OrganizationRole.CustomerAdmin));

        var response = await factory.CreateClientAs(alice).PutAsJsonAsync($"/api/v1/organizations/{org.Id}",
            new UpdateOrganizationRequest(null, null, OrganizationStatus.Suspended, org.ConcurrencyStamp), Json);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Delete_IsSoft_AndRestrictedToPlatformAdmin()
    {
        var org = await factory.SeedOrganizationAsync("Delete " + Guid.NewGuid());

        var byOperator = await factory.CreateClientAs(TestUser.Operator()).DeleteAsync($"/api/v1/organizations/{org.Id}");
        var admin = factory.CreateClientAs(TestUser.Admin());
        var byAdmin = await admin.DeleteAsync($"/api/v1/organizations/{org.Id}");
        var afterDelete = await admin.GetAsync($"/api/v1/organizations/{org.Id}");

        Assert.Equal(HttpStatusCode.Forbidden, byOperator.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, byAdmin.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, afterDelete.StatusCode);
        var row = await factory.WithDbAsync(db => db.Organizations.IgnoreQueryFilters().SingleAsync(o => o.Id == org.Id));
        Assert.True(row.IsDeleted);
        Assert.NotNull(row.DeletedAt);
    }

    [Fact]
    public async Task AddingMember_GrantsAccessToThatOrganizationOnly()
    {
        var carol = TestUser.Customer();
        var org = await factory.SeedOrganizationAsync("Member " + Guid.NewGuid());
        var carolClient = factory.CreateClientAs(carol);

        var before = await carolClient.GetAsync($"/api/v1/organizations/{org.Id}");
        var add = await factory.CreateClientAs(TestUser.Operator())
            .PostAsJsonAsync($"/api/v1/organizations/{org.Id}/members", new AddMemberRequest(carol.ObjectId, OrganizationRole.CustomerUser), Json);
        var after = await carolClient.GetAsync($"/api/v1/organizations/{org.Id}");
        var duplicate = await factory.CreateClientAs(TestUser.Operator())
            .PostAsJsonAsync($"/api/v1/organizations/{org.Id}/members", new AddMemberRequest(carol.ObjectId, OrganizationRole.CustomerUser), Json);

        Assert.Equal(HttpStatusCode.NotFound, before.StatusCode);
        Assert.Equal(HttpStatusCode.Created, add.StatusCode);
        Assert.Equal(HttpStatusCode.OK, after.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
    }
}
