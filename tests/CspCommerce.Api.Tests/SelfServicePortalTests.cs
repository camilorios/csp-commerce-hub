using System.Net;
using System.Net.Http.Json;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Organizations;
using CspCommerce.Api.Security;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Tests;

/// <summary>
/// PORTAL-SS-ADMIN-01: the partner's "Portales de autoservicio": state per customer, suspension that really blocks the
/// customer's users (JIT and existing memberships) without deleting data, reactivation, and "Relanzar" (per-customer sync +
/// draft statements, each step under its existing policy). Partner Center is the fake; nothing real is called.
/// </summary>
public sealed class SelfServicePortalTests : IDisposable
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;

    // Default decision cache (60 s): suspending must apply at once anyway.
    private readonly ApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    private Task<Organization> SeedAsync(string name, Guid? tenant = null, OrganizationStatus status = OrganizationStatus.Active) =>
        _factory.WithDbAsync(async db =>
        {
            var org = new Organization { Name = name, CountryCode = "GT", PartnerCenterTenantId = tenant ?? Guid.NewGuid(), Status = status };
            db.Organizations.Add(org);
            await db.SaveChangesAsync();
            return org;
        });

    private Task<int> AddMemberAsync(Guid organizationId, Guid user, DateTimeOffset? lastSignIn = null) =>
        _factory.WithDbAsync(db =>
        {
            db.OrganizationMemberships.Add(new OrganizationMembership
            {
                OrganizationId = organizationId,
                UserObjectId = user,
                Role = OrganizationRole.CustomerUser,
                LastSignInAt = lastSignIn,
            });
            return db.SaveChangesAsync();
        });

    private static async Task<string?> ProblemCodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<ProblemDetails>(Json))!.Extensions.TryGetValue("code", out var code) ? code?.ToString() : null;

    private static Task<HttpResponseMessage> SuspendAsync(HttpClient client, Guid id, string? reason = "Contrato terminado") =>
        client.PostAsJsonAsync($"/api/v1/organizations/{id}/portal/suspend", new SuspendPortalRequest(reason), Json);

    [Fact]
    public async Task Overview_CountsEachState_AndTheOrganizationsListShowsAndFiltersIt()
    {
        var used = await SeedAsync("Alfa");
        var unused = await SeedAsync("Beta");
        var suspended = await SeedAsync("Gamma", status: OrganizationStatus.Suspended);
        var lastSignIn = new DateTimeOffset(2026, 11, 20, 15, 0, 0, TimeSpan.Zero);
        await AddMemberAsync(used.Id, Guid.NewGuid(), lastSignIn);
        var op = _factory.CreateClientAs(TestUser.Operator());

        var overview = await op.GetFromJsonAsync<SelfServicePortalOverviewDto>("/api/v1/self-service-portals", Json);
        var onlyUnused = await op.GetFromJsonAsync<SelfServicePortalOverviewDto>("/api/v1/self-service-portals?state=Unused", Json);
        var orgs = await op.GetFromJsonAsync<PagedResult<OrganizationDto>>("/api/v1/organizations", Json);
        var filtered = await op.GetFromJsonAsync<PagedResult<OrganizationDto>>("/api/v1/organizations?portal=Suspended", Json);

        Assert.Equal((3, 1, 1, 1), (overview!.Total, overview.Active, overview.Unused, overview.Suspended));
        Assert.Equal(lastSignIn, overview.LastAccessAt);
        Assert.Equal(["Alfa", "Beta", "Gamma"], overview.Customers.Items.Select(i => i.Name));
        var alfa = overview.Customers.Items[0];
        Assert.Equal((SelfServicePortalState.Active, 1, 1, (DateTimeOffset?)lastSignIn), (alfa.State, alfa.ActiveMembers, alfa.TotalMembers, alfa.LastAccessAt));
        Assert.Equal([unused.Id], onlyUnused!.Customers.Items.Select(i => i.OrganizationId));
        Assert.Equal(3, onlyUnused.Total);
        Assert.Equal(
            [(used.Id, SelfServicePortalState.Active), (unused.Id, SelfServicePortalState.Unused), (suspended.Id, SelfServicePortalState.Suspended)],
            orgs!.Items.Select(o => (o.Id, o.Portal!.Value)));
        Assert.Equal([suspended.Id], filtered!.Items.Select(o => o.Id));
    }

    [Fact]
    public async Task Customers_GetNoPortalState_AndCannotManagePortals()
    {
        var tenant = Guid.NewGuid();
        var org = await SeedAsync("Contoso", tenant);
        var admin = _factory.CreateClientAs(TestUser.FromCustomerTenant(tenant));

        var own = await admin.GetFromJsonAsync<PagedResult<OrganizationDto>>("/api/v1/organizations", Json);
        var list = await admin.GetAsync("/api/v1/self-service-portals");
        var suspend = await SuspendAsync(admin, org.Id);
        var reactivate = await admin.PostAsJsonAsync($"/api/v1/organizations/{org.Id}/portal/reactivate", new ReactivatePortalRequest(), Json);
        var relaunch = await admin.PostAsync($"/api/v1/organizations/{org.Id}/portal/relaunch", null);

        Assert.Null(Assert.Single(own!.Items).Portal);
        Assert.Equal(
            [HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden],
            new[] { list.StatusCode, suspend.StatusCode, reactivate.StatusCode, relaunch.StatusCode });
        Assert.Equal(OrganizationStatus.Active, (await _factory.WithDbAsync(db => db.Organizations.SingleAsync(o => o.Id == org.Id))).Status);
    }

    [Theory]
    [InlineData(PartnerRoles.PartnerOperator)]
    [InlineData(PartnerRoles.FinanceAnalyst)]
    public async Task OnlyPlatformAdmins_SuspendOrReactivate(string role)
    {
        var org = await SeedAsync("Contoso");
        var staff = _factory.CreateClientAs(new TestUser(Guid.NewGuid(), role));

        var suspend = await SuspendAsync(staff, org.Id);
        var reactivate = await staff.PostAsJsonAsync($"/api/v1/organizations/{org.Id}/portal/reactivate", new ReactivatePortalRequest(), Json);

        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden), (suspend.StatusCode, reactivate.StatusCode));
    }

    [Fact]
    public async Task Suspend_RequiresAReason_AndCannotRunTwice()
    {
        var org = await SeedAsync("Contoso");
        var admin = _factory.CreateClientAs(TestUser.Admin());

        var noReason = await SuspendAsync(admin, org.Id, " ");
        var first = await SuspendAsync(admin, org.Id);
        var again = await SuspendAsync(admin, org.Id);
        var missing = await SuspendAsync(admin, Guid.NewGuid());

        Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("portal-already-suspended", await ProblemCodeAsync(again));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Suspending_BlocksTheCustomersUsers_AtOnce_KeepsTheData_AndReactivatingGivesAccessBack()
    {
        var tenant = Guid.NewGuid();
        var org = await SeedAsync("Contoso", tenant);
        var globalAdmin = TestUser.FromCustomerTenant(tenant);
        var homeMember = TestUser.Customer(); // assigned by hand (partner's tenant, no partner role)
        await AddMemberAsync(org.Id, homeMember.ObjectId);
        var customer = _factory.CreateClientAs(globalAdmin);
        var member = _factory.CreateClientAs(homeMember);
        Assert.Equal(HttpStatusCode.OK, (await customer.GetAsync($"/api/v1/organizations/{org.Id}")).StatusCode); // JIT membership, decision cached
        Assert.Equal(HttpStatusCode.OK, (await member.GetAsync($"/api/v1/organizations/{org.Id}")).StatusCode);
        var platformAdmin = TestUser.Admin();
        var admin = _factory.CreateClientAs(platformAdmin);

        var suspended = await (await SuspendAsync(admin, org.Id, "  Contrato terminado  ")).Content.ReadFromJsonAsync<SelfServicePortalDto>(Json);
        var blocked = await customer.GetAsync($"/api/v1/organizations/{org.Id}");
        var blockedSubscriptions = await customer.GetAsync($"/api/v1/organizations/{org.Id}/subscriptions");
        var me = await customer.GetFromJsonAsync<MeDto>("/api/v1/me", Json);
        var newcomer = await _factory.CreateClientAs(TestUser.FromCustomerTenant(tenant)).GetAsync($"/api/v1/organizations/{org.Id}");
        var memberBlocked = await member.GetAsync($"/api/v1/organizations/{org.Id}");
        var partnerSees = await _factory.CreateClientAs(TestUser.Operator()).GetAsync($"/api/v1/organizations/{org.Id}");

        Assert.Equal((SelfServicePortalState.Suspended, "Contrato terminado", (Guid?)platformAdmin.ObjectId, 0, 2),
            (suspended!.State, suspended.SuspensionReason, suspended.SuspendedBy, suspended.ActiveMembers, suspended.TotalMembers));
        Assert.NotNull(suspended.SuspendedAt);
        Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
        var problem = await blocked.Content.ReadFromJsonAsync<ProblemDetails>(Json);
        Assert.Equal("El acceso de tu organización a este portal está suspendido. Contacta a tu partner.", problem!.Title);
        Assert.Equal("OrganizationSuspended", problem.Extensions["code"]?.ToString());
        Assert.Equal(HttpStatusCode.Forbidden, blockedSubscriptions.StatusCode);
        Assert.Equal((false, CustomerAccessReason.OrganizationSuspended), (me!.Access!.Granted, me.Access.Reason));
        Assert.Empty(me.Organizations);
        Assert.Equal(HttpStatusCode.Forbidden, newcomer.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, memberBlocked.StatusCode); // no membership left: indistinguishable from missing
        Assert.Equal(HttpStatusCode.OK, partnerSees.StatusCode);

        var stored = await _factory.WithDbAsync(async db => new
        {
            Org = await db.Organizations.IgnoreQueryFilters().SingleAsync(o => o.Id == org.Id),
            Members = await db.OrganizationMemberships.IgnoreQueryFilters().Where(m => m.OrganizationId == org.Id).ToListAsync(),
            Audits = await db.AuditEntries.Where(a => a.Action == SelfServicePortalEndpoints.AuditSuspended && a.EntityId == org.Id).ToListAsync(),
        });
        Assert.False(stored.Org.IsDeleted);
        Assert.Equal(2, stored.Members.Count);
        Assert.All(stored.Members, m => Assert.Equal((true, "OrganizationSuspended"), (m.IsDeleted, m.RevokedReason)));
        Assert.Equal(platformAdmin.ObjectId, Assert.Single(stored.Audits).ActorObjectId);

        var reactivated = await admin.PostAsJsonAsync($"/api/v1/organizations/{org.Id}/portal/reactivate", new ReactivatePortalRequest(), Json);
        var back = await reactivated.Content.ReadFromJsonAsync<SelfServicePortalDto>(Json);
        var customerBack = await customer.GetAsync($"/api/v1/organizations/{org.Id}");
        var memberBack = await member.GetAsync($"/api/v1/organizations/{org.Id}");

        Assert.Equal((SelfServicePortalState.Active, null, null, null, 2),
            (back!.State, back.SuspensionReason, back.SuspendedBy, back.SuspendedAt, back.ActiveMembers));
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (customerBack.StatusCode, memberBack.StatusCode));
        Assert.Equal(1, await _factory.WithDbAsync(db => db.AuditEntries.CountAsync(a => a.Action == SelfServicePortalEndpoints.AuditReactivated && a.EntityId == org.Id)));
        var again = await admin.PostAsJsonAsync($"/api/v1/organizations/{org.Id}/portal/reactivate", new ReactivatePortalRequest(), Json);
        Assert.Equal("portal-not-suspended", await ProblemCodeAsync(again));
    }

    private async Task<(Organization Org, Guid InvoiceId)> SeedBillingAsync()
    {
        var tenant = Guid.NewGuid();
        var org = await SeedAsync("Contoso", tenant);
        var invoiceId = await _factory.WithDbAsync(async db =>
        {
            var older = new PartnerInvoice
            {
                InvoiceNumber = "G000000001",
                IngestStatus = InvoiceIngestStatus.Ingested,
                IngestedAt = DateTimeOffset.UtcNow.AddDays(-30),
                Currency = "USD",
            };
            var latest = new PartnerInvoice
            {
                InvoiceNumber = "G000000002",
                IngestStatus = InvoiceIngestStatus.Ingested,
                IngestedAt = DateTimeOffset.UtcNow.AddHours(-1),
                Currency = "USD",
            };
            db.PartnerInvoices.AddRange(older, latest);
            await db.SaveChangesAsync();
            ReconciliationLine Line(Guid invoice, Guid? organizationId, Guid customerTenant, decimal subtotal) => new()
            {
                PartnerInvoiceId = invoice,
                CustomerTenantId = customerTenant,
                OrganizationId = organizationId,
                CustomerName = "Contoso",
                ProductId = "CFQ7TTC0LH18",
                SkuId = "0001",
                ProductName = "Microsoft 365 Business Basic",
                SubscriptionId = "SUB-1",
                ChargeType = "new",
                UnitPrice = 6m,
                EffectiveUnitPrice = 6m,
                BillableQuantity = 10m,
                Subtotal = subtotal,
                Total = subtotal,
                Currency = "USD",
            };
            // Ingested before the customer was synced: unassigned, so no statement was built for it.
            db.ReconciliationLines.AddRange(
                Line(latest.Id, null, tenant, 60m),
                Line(latest.Id, null, Guid.NewGuid(), 30m),
                Line(older.Id, null, tenant, 50m));
            await db.SaveChangesAsync();
            return latest.Id;
        });
        return (org, invoiceId);
    }

    [Fact]
    public async Task Relaunch_ByAPlatformAdmin_QueuesThisCustomersSync_AndRebuildsItsDraftFromTheLatestInvoice()
    {
        var (org, invoiceId) = await SeedBillingAsync();
        var admin = _factory.CreateClientAs(TestUser.Admin());

        var response = await admin.PostAsync($"/api/v1/organizations/{org.Id}/portal/relaunch", null);
        var result = await response.Content.ReadFromJsonAsync<RelaunchPortalResult>(Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(RelaunchStepStatus.Done, result!.Sync.Status);
        Assert.Equal((RelaunchStepStatus.Done, (Guid?)invoiceId, "G000000002", 1, 1, 0),
            (result.Statements.Status, result.Statements.PartnerInvoiceId, result.Statements.InvoiceNumber, result.Statements.LinesAssigned,
             result.Statements.Created, result.Statements.Rebuilt));
        var stored = await _factory.WithDbAsync(async db => new
        {
            Run = await db.SyncRuns.SingleAsync(r => r.Id == result.Sync.SyncRunId),
            Statement = await db.CustomerStatements.Include(s => s.Lines).SingleAsync(s => s.OrganizationId == org.Id),
            Others = await db.CustomerStatements.CountAsync(s => s.OrganizationId != org.Id),
            OtherLine = await db.ReconciliationLines.CountAsync(l => l.PartnerInvoiceId == invoiceId && l.OrganizationId == null),
        });
        Assert.Equal((SyncKind.Subscriptions, SyncTrigger.Manual, (Guid?)org.Id, org.Id.ToString()),
            (stored.Run.Kind, stored.Run.Trigger, stored.Run.OrganizationId, stored.Run.Scope));
        Assert.Equal((StatementStatus.Draft, invoiceId, 60m), (stored.Statement.Status, stored.Statement.PartnerInvoiceId, stored.Statement.CostUsd));
        Assert.Equal((0, 1), (stored.Others, stored.OtherLine));
        Assert.Equal(1, await _factory.WithDbAsync(db => db.AuditEntries.CountAsync(a => a.Action == SelfServicePortalEndpoints.AuditRelaunched && a.EntityId == org.Id)));
    }

    [Fact]
    public async Task Relaunch_LeavesApprovedStatementsAlone()
    {
        var (org, invoiceId) = await SeedBillingAsync();
        await _factory.WithDbAsync(async db =>
        {
            db.CustomerStatements.Add(new CustomerStatement
            {
                OrganizationId = org.Id,
                PartnerInvoiceId = invoiceId,
                Number = "EC-APPROVED",
                Currency = "USD",
                Status = StatementStatus.Approved,
                CostUsd = 1m,
            });
            return await db.SaveChangesAsync();
        });

        var result = await (await _factory.CreateClientAs(TestUser.Finance()).PostAsync($"/api/v1/organizations/{org.Id}/portal/relaunch", null))
            .Content.ReadFromJsonAsync<RelaunchPortalResult>(Json);

        Assert.Equal((0, 0, 1), (result!.Statements.Created, result.Statements.Rebuilt, result.Statements.SkippedNotDraft));
        var statement = await _factory.WithDbAsync(db => db.CustomerStatements.SingleAsync(s => s.OrganizationId == org.Id));
        Assert.Equal((StatementStatus.Approved, 1m), (statement.Status, statement.CostUsd));
    }

    [Fact]
    public async Task Relaunch_RunsOnlyTheStepsTheRoleAllows()
    {
        var (org, _) = await SeedBillingAsync();

        var asOperator = await (await _factory.CreateClientAs(TestUser.Operator()).PostAsync($"/api/v1/organizations/{org.Id}/portal/relaunch", null))
            .Content.ReadFromJsonAsync<RelaunchPortalResult>(Json);
        var asFinance = await (await _factory.CreateClientAs(TestUser.Finance()).PostAsync($"/api/v1/organizations/{org.Id}/portal/relaunch", null))
            .Content.ReadFromJsonAsync<RelaunchPortalResult>(Json);

        Assert.NotEqual(RelaunchStepStatus.NotAllowed, asOperator!.Sync.Status);
        Assert.Equal(RelaunchStepStatus.NotAllowed, asOperator.Statements.Status);
        Assert.Equal(RelaunchStepStatus.NotAllowed, asFinance!.Sync.Status);
        Assert.Equal(RelaunchStepStatus.Done, asFinance.Statements.Status);
    }

    [Fact]
    public async Task Relaunch_WithoutTenantOrInvoice_SaysWhy()
    {
        var org = await _factory.WithDbAsync(async db =>
        {
            var o = new Organization { Name = "Sin tenant", CountryCode = "GT" };
            db.Organizations.Add(o);
            await db.SaveChangesAsync();
            return o;
        });

        var result = await (await _factory.CreateClientAs(TestUser.Admin()).PostAsync($"/api/v1/organizations/{org.Id}/portal/relaunch", null))
            .Content.ReadFromJsonAsync<RelaunchPortalResult>(Json);

        Assert.Equal((RelaunchStepStatus.Skipped, SelfServicePortalEndpoints.CodeNotLinked), (result!.Sync.Status, result.Sync.Code));
        Assert.Equal((RelaunchStepStatus.Skipped, SelfServicePortalEndpoints.CodeNoIngestedInvoice), (result.Statements.Status, result.Statements.Code));
    }
}
