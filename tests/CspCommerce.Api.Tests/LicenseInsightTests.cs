using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Azure.Identity;
using CspCommerce.Api.Domain;
using CspCommerce.Api.LicenseInsight;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Npgsql;

namespace CspCommerce.Api.Tests;

/// <summary>
/// LICENSE-INSIGHT-01 (phase 1): the C# port of Reporte-Adopcion-M365.ps1 over sample CSV/JSON (Fixtures/LicenseInsight), and
/// the partner endpoints, job, consent, concealed names, isolation and feature flag. Graph is always the fake handler.
/// </summary>
public class LicenseInsightCalculatorTests
{
    private static IReadOnlyList<UsageReportRow> Csv(string report) => UsageCsv.Parse(File.ReadAllText(FakeLicenseGraph.FixturePath(report + ".csv")));

    private static IReadOnlyList<JsonElement> Values(string file) =>
        JsonDocument.Parse(File.ReadAllText(FakeLicenseGraph.FixturePath(file))).RootElement.GetProperty("value").EnumerateArray().ToList();

    internal static LicenseInsightInput Input(bool copilot = false, Func<string, IReadOnlyList<UsageReportRow>>? reports = null)
    {
        reports ??= Csv;
        return new LicenseInsightInput(
            "D30",
            Values("subscribedSkus.json").Select(s => LicenseUsageClient.ParseSku(s)!).ToList(),
            Values("users.json").Select(u => LicenseUsageClient.ParseUser(u)!).ToList(),
            reports("getM365AppUserDetail"), reports("getEmailActivityUserDetail"), reports("getTeamsUserActivityUserDetail"),
            reports("getOffice365ActiveUserDetail"), copilot ? reports("getMicrosoft365CopilotUsageUserDetail") : null);
    }

    private static LicenseInsightUserRecord User(LicenseInsightResult r, string upn) =>
        r.Users.Single(u => u.UserPrincipalName.Equals(upn, StringComparison.OrdinalIgnoreCase));

    [Fact]
    public void Csv_ReadsBomQuotedFieldsAndHeadersCaseInsensitively()
    {
        var rows = UsageCsv.Parse("\uFEFFReport Refresh Date,User Principal Name,Display Name\r\n2026-11-28,ana@contoso.com,\"Pérez, \"\"Ana\"\"\"\r\n");

        var row = Assert.Single(rows);
        Assert.Equal("ana@contoso.com", row["user principal name"]);
        Assert.Equal("Pérez, \"Ana\"", row["Display Name"]);
        Assert.Equal("2026-11-28", row["Report Refresh Date"]);
    }

    [Fact]
    public void IncludedTools_OnlyEnabledPlansThatApplyToUsers()
    {
        var r = LicenseInsightCalculator.Calculate(Input());

        // SPB: Office apps, Exchange, Teams, SharePoint (also OneDrive) and Forms; Planner is a Company plan, so not per user.
        Assert.Equal(["Word", "Excel", "PowerPoint", "OneNote", "Correo", "Teams", "OneDrive", "SharePoint", "Forms"], User(r, "ana@contoso.com").IncludedKeys);
        // Beto's TEAMS1 is in disabledPlans: Teams is not his, and it is not counted as unused.
        var beto = User(r, "beto@contoso.com");
        Assert.DoesNotContain("Teams", beto.IncludedKeys);
        Assert.Equal(7, beto.MeasurableTools);
        Assert.DoesNotContain("Teams", beto.UnusedKeys);
        // Tools Microsoft reports no usage for are "included without usage data".
        Assert.Equal(["Forms", "PowerAutomate"], User(r, "dario@contoso.com").IncludedWithoutUsageDataKeys);
        // Copilot is not measurable without its report.
        Assert.DoesNotContain(r.Tools, t => t.Key == "Copilot");
        Assert.Contains(LicenseInsightCalculator.Calculate(Input(copilot: true)).Tools, t => t.Key == "Copilot");
    }

    [Fact]
    public void Users_OnlyMembers_DisabledExcluded_UsageCrossedByUpnCaseInsensitive()
    {
        var r = LicenseInsightCalculator.Calculate(Input());

        Assert.Equal(["ana@contoso.com", "Beto@contoso.com", "carla@contoso.com", "dario@contoso.com", "fito@contoso.com", "gil@contoso.com"],
            r.Users.Select(u => u.UserPrincipalName));
        Assert.Equal(4, r.UsersLicensed);
        Assert.Equal(1, r.LicensedWithoutMeasurableTools);
        var ana = User(r, "ana@contoso.com");
        Assert.True(ana.Used["Correo"]); // Outlook used, no mail sent: still counts (script: mailActive -or Outlook)
        Assert.True(ana.Used["OneDrive"] && ana.Used["SharePoint"]);
        Assert.Equal(new DateOnly(2026, 11, 27), ana.LastActivityDate);
        var carla = User(r, "carla@contoso.com");
        Assert.Equal(LicenseInsightCalculator.NoDepartment, carla.Department);
        Assert.False(carla.Used["OneDrive"]); // 2026-10-01 is before the cut-off (2026-11-28 minus 30 days)
        Assert.True(carla.Used["Correo"] && carla.Used["Teams"]);
        Assert.True(User(r, "beto@contoso.com").Word); // "Beto@" in Entra, "beto@" in the reports
    }

    [Theory]
    [InlineData(0, 0, 0, LicenseInsightSegment.NoMeasurableTools)]
    [InlineData(5, 0, 0, LicenseInsightSegment.Inactive)]
    [InlineData(7, 1, 14.3, LicenseInsightSegment.Low)]
    [InlineData(10, 4, 39.9, LicenseInsightSegment.Low)]
    [InlineData(5, 2, 40, LicenseInsightSegment.Medium)]
    [InlineData(10, 8, 79.9, LicenseInsightSegment.Medium)]
    [InlineData(5, 4, 80, LicenseInsightSegment.High)]
    public void Segments_FollowThresholds40And80(int measurable, int used, double adoption, LicenseInsightSegment expected) =>
        Assert.Equal(expected, LicenseInsightCalculator.SegmentOf(measurable, used, adoption));

    [Fact]
    public void Summaries_PerToolPlatformSegmentAndDepartment()
    {
        var r = LicenseInsightCalculator.Calculate(Input());

        Assert.Equal(
            [LicenseInsightSegment.High, LicenseInsightSegment.Low, LicenseInsightSegment.Medium, LicenseInsightSegment.Inactive, LicenseInsightSegment.NoMeasurableTools],
            new[] { "ana@contoso.com", "beto@contoso.com", "carla@contoso.com", "dario@contoso.com", "fito@contoso.com" }.Select(u => User(r, u).Segment));
        Assert.Equal(14.3, User(r, "beto@contoso.com").AdoptionPercent);
        Assert.All(r.Segments, s => Assert.Equal((1, 25.0), (s.Users, s.Percent)));
        var teams = r.Tools.Single(t => t.Key == "Teams");
        Assert.Equal((3, (int?)2, (int?)1, (double?)66.7), (teams.LicensedUsers, teams.UsersUsing, teams.UsersNotUsing, teams.AdoptionPercent));
        var mail = r.Tools.Single(t => t.Key == "Correo");
        Assert.Equal((4, (int?)2, (double?)50.0), (mail.LicensedUsers, mail.UsersUsing, mail.AdoptionPercent));
        Assert.Equal([("Windows", 1), ("Mac", 0), ("Web", 1), ("Movil", 1)], r.Platforms.Select(p => (p.Platform, p.Users)));
        // Group-Object is case-insensitive: "Ventas" and "ventas" are one department, named as first seen.
        var ventas = r.Departments[0];
        Assert.Equal(("Ventas", 2), (ventas.Department, ventas.Users));
        Assert.Equal(100.0, ventas.ToolPercent["Teams"]); // only Ana has Teams in Ventas
    }

    [Fact]
    public void LicenseSummary_Inventory_HoldersAndUnlimited()
    {
        var r = LicenseInsightCalculator.Calculate(Input());

        // Company SKUs are not user licenses; ordered by assigned seats.
        Assert.Equal(["SPB", "FLOW_FREE", "O365_BUSINESS_ESSENTIALS"], r.Licenses.Select(l => l.SkuPartNumber));
        var spb = r.Licenses[0];
        Assert.Equal("Microsoft 365 Business Premium", spb.DisplayName);
        Assert.Equal(((int?)10, false, 4, (int?)6, 1), (spb.Purchased, spb.Unlimited, spb.Assigned, spb.Available, spb.AssignedToDisabled));
        Assert.Equal((3, (int?)2, (int?)1, (double?)66.7), (spb.UsersAnalyzed, spb.ActiveUsers, spb.InactiveUsers, spb.ActivePercent));
        Assert.Equal(38.1, spb.AverageAdoption);
        Assert.Contains("Planner", spb.IncludedTools); // the SKU includes it, even if not per user
        var flow = r.Licenses[1];
        Assert.Equal(((int?)null, true, (int?)null, 1), (flow.Purchased, flow.Unlimited, flow.Available, flow.UsersAnalyzed));
        var basic = r.Licenses[2];
        Assert.Equal(((int?)5, (int?)3, 1, 1), (basic.Purchased, basic.Available, basic.Suspended, basic.ActiveUsers ?? -1));
    }

    [Fact]
    public void ConcealedNames_KeepOnlyLicenseAndToolAggregates()
    {
        var r = LicenseInsightCalculator.Calculate(Input(reports: name => UsageCsv.Parse(FakeLicenseGraph.Concealed(name))));

        Assert.True(r.NamesConcealed);
        Assert.False(LicenseInsightCalculator.UpnVisible(UsageCsv.Parse(FakeLicenseGraph.Concealed("getM365AppUserDetail"))));
        Assert.All(r.Tools, t => Assert.Null(t.UsersUsing));
        Assert.Equal(3, r.Tools.Single(t => t.Key == "Teams").LicensedUsers);
        Assert.Empty(r.Segments);
        Assert.Empty(r.Departments);
        var spb = r.Licenses[0];
        Assert.Equal((10, 4, 3), (spb.Purchased!.Value, spb.Assigned, spb.UsersAnalyzed));
        Assert.Null(spb.ActiveUsers);
        Assert.Null(spb.AverageAdoption);
    }

    [Fact]
    public void TokenFailures_WithoutConsent_AreConsentRequired()
    {
        var noConsent = LicenseInsightGraphException.FromToken(new AuthenticationFailedException(
            "ClientAssertionCredential authentication failed: AADSTS700016: Application with identifier 'ed6c0188-…' was not found in the directory."));
        var other = LicenseInsightGraphException.FromToken(new AuthenticationFailedException("ManagedIdentityCredential authentication unavailable."));

        Assert.Equal(LicenseInsightFailure.ConsentRequired, noConsent.Kind);
        Assert.Equal(LicenseInsightFailure.Configuration, other.Kind);
        Assert.Equal(LicenseInsightFailure.ConsentRequired, LicenseInsightGraphException.FromGraph("x", HttpStatusCode.Forbidden, "Authorization_RequestDenied").Kind);
        Assert.Equal(LicenseInsightFailure.ConsentRequired, LicenseInsightGraphException.FromGraph("x", HttpStatusCode.Unauthorized, null).Kind);
        Assert.Equal(LicenseInsightFailure.Graph, LicenseInsightGraphException.FromGraph("x", HttpStatusCode.TooManyRequests, null).Kind);
    }

    [Fact]
    public void Defaults_FlagOff_CopilotOn_FederatedCredential()
    {
        var o = new LicenseInsightOptions();

        Assert.False(o.Enabled);
        Assert.True(o.IncludeCopilot); // Alber, 30/11/2026: Copilot on by default, can be turned off
        Assert.Equal("D30", o.Period);
        Assert.Equal(LicenseInsightCredentialMode.FederatedManagedIdentity, o.Credential.Mode);
    }

    [Fact]
    public void Schedule_KeyPerIsoWeek_AndWindow()
    {
        var org = Guid.NewGuid();
        var monday = new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
        var schedule = new LicenseInsightScheduleOptions();

        Assert.Equal(LicenseInsightService.ScheduleKey(org, monday), LicenseInsightService.ScheduleKey(org, monday.AddDays(6)));
        Assert.NotEqual(LicenseInsightService.ScheduleKey(org, monday), LicenseInsightService.ScheduleKey(org, monday.AddDays(7)));
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 11, 0, 0, TimeSpan.Zero), LicenseInsightService.WeekWindowStart(monday.AddDays(3), schedule));
    }
}

public sealed class LicenseInsightApiTests : IDisposable
{
    private static readonly JsonSerializerOptions Json = HttpClientJson.Options;

    private readonly ApiFactory _factory = new()
    {
        Settings = new()
        {
            ["LicenseInsight:Enabled"] = "true",
            // The weekly scheduler is covered by its own test; here only console relaunches run.
            ["LicenseInsight:Schedule:Enabled"] = "false",
        },
    };

    public void Dispose() => _factory.Dispose();

    private sealed record Caller(Guid? ObjectId, Guid? TenantId, bool IsHomeTenant, bool IsPartnerStaff = false) : ICurrentUser
    {
        public string? CorrelationId => null;
    }

    internal static Task<Organization> SeedAsync(ApiFactory factory, string name, Guid? tenant = null, Guid? member = null,
        OrganizationStatus status = OrganizationStatus.Active, bool linked = true) =>
        factory.WithDbAsync(async db =>
        {
            var org = new Organization { Name = name, CountryCode = "GT", PartnerCenterTenantId = linked ? tenant ?? Guid.NewGuid() : null, Status = status };
            if (member is { } m)
            {
                org.Memberships.Add(new OrganizationMembership { UserObjectId = m, Role = OrganizationRole.CustomerAdmin });
            }
            db.Organizations.Add(org);
            await db.SaveChangesAsync();
            return org;
        });

    private async Task<LicenseInsightOverviewDto> RunToEndAsync(HttpClient client, Guid id)
    {
        var post = await client.PostAsync($"/api/v1/organizations/{id}/license-insight/runs", null);
        Assert.Equal(HttpStatusCode.Accepted, post.StatusCode);
        for (var i = 0; i < 200; i++)
        {
            var overview = await client.GetFromJsonAsync<LicenseInsightOverviewDto>($"/api/v1/organizations/{id}/license-insight", Json);
            if (overview!.LatestRun is { Status: not (LicenseInsightRunStatus.Pending or LicenseInsightRunStatus.Running) })
            {
                return overview;
            }
            await Task.Delay(50);
        }
        throw new TimeoutException("The license insight run did not finish.");
    }

    [Fact]
    public async Task Relaunch_ReadsTheCustomerTenant_AndStoresRunUsersAndLicenses()
    {
        var tenant = Guid.NewGuid();
        var org = await SeedAsync(_factory, "Contoso", tenant);
        var op = _factory.CreateClientAs(TestUser.Operator());

        var overview = await RunToEndAsync(op, org.Id);

        var run = overview.LatestRun!;
        Assert.Equal(LicenseInsightRunStatus.Succeeded, run.Status);
        Assert.Equal((LicenseInsightTrigger.Manual, "D30", "Contoso Ltda."), (run.Trigger, run.Period, run.TenantDisplayName));
        Assert.Equal(new DateOnly(2026, 11, 28), run.ReportRefreshDate);
        Assert.Equal((6, 4, 1, false), (run.UsersAnalyzed, run.UsersLicensed, run.LicensedWithoutMeasurableTools, run.NamesConcealed));
        // Copilot is on by default; the fake beta endpoint answers 404: not measurable, and the run still succeeds.
        Assert.False(run.CopilotAvailable);
        Assert.Contains(_factory.LicenseGraph.Requests, r => r.Uri.ToString().Contains("/beta/reports/getMicrosoft365CopilotUsageUserDetail", StringComparison.Ordinal));
        var report = overview.Report!;
        Assert.Equal(run.Id, report.Run.Id);
        Assert.Equal(["SPB", "FLOW_FREE", "O365_BUSINESS_ESSENTIALS"], report.Licenses.Select(l => l.SkuPartNumber));
        Assert.Equal(4, report.Segments.Count);
        Assert.Equal(66.7, report.Tools.Single(t => t.Key == "Teams").AdoptionPercent);
        Assert.Equal(6, await _factory.WithDbAsync(db => db.LicenseInsightUsers.CountAsync(u => u.RunId == run.Id)));
        // App-only in the customer's tenant, read-only, users paged, and never the tenant's report settings.
        Assert.All(_factory.LicenseGraph.Requests, r => Assert.Equal(HttpMethod.Get, r.Method));
        Assert.DoesNotContain(_factory.LicenseGraph.Requests, r => r.Uri.ToString().Contains("reportSettings", StringComparison.OrdinalIgnoreCase));
        Assert.All(_factory.LicenseGraph.Requests, r => Assert.Equal(tenant, r.Tenant));
        Assert.True(_factory.LicenseGraph.Requests.Count(r => r.Uri.AbsolutePath.EndsWith("/users", StringComparison.Ordinal)) >= 3);
    }

    [Fact]
    public async Task Copilot_ReadWhenTheBetaReportAnswers()
    {
        var org = await SeedAsync(_factory, "Contoso Copilot");
        _factory.LicenseGraph.CopilotStatus = null;

        var run = (await RunToEndAsync(_factory.CreateClientAs(TestUser.Operator()), org.Id)).LatestRun!;

        Assert.Equal(LicenseInsightRunStatus.Succeeded, run.Status);
        Assert.True(run.CopilotAvailable);
    }

    [Fact]
    public async Task Copilot_CanBeTurnedOffByConfiguration()
    {
        using var factory = new ApiFactory
        {
            Settings = new() { ["LicenseInsight:Enabled"] = "true", ["LicenseInsight:Schedule:Enabled"] = "false", ["LicenseInsight:IncludeCopilot"] = "false" },
        };
        var org = await SeedAsync(factory, "Sin Copilot");
        factory.LicenseGraph.CopilotStatus = null;

        var run = (await RunToEndAsync(factory.CreateClientAs(TestUser.Operator()), org.Id)).LatestRun!;

        Assert.Equal(LicenseInsightRunStatus.Succeeded, run.Status);
        Assert.False(run.CopilotAvailable);
        Assert.DoesNotContain(factory.LicenseGraph.Requests, r => r.Uri.AbsolutePath.Contains("/beta/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ConcealedNames_NoUserRows_OnlyAggregates()
    {
        foreach (var report in LicenseUsageClient.Reports)
        {
            _factory.LicenseGraph.Csv[report] = FakeLicenseGraph.Concealed(report);
        }
        var org = await SeedAsync(_factory, "Fabrikam");

        var overview = await RunToEndAsync(_factory.CreateClientAs(TestUser.Operator()), org.Id);

        Assert.Equal(LicenseInsightRunStatus.Succeeded, overview.LatestRun!.Status);
        Assert.True(overview.LatestRun.NamesConcealed);
        Assert.Equal(0, await _factory.WithDbAsync(db => db.LicenseInsightUsers.CountAsync(u => u.RunId == overview.LatestRun.Id)));
        Assert.Equal(3, overview.Report!.Licenses.Count);
        Assert.All(overview.Report.Licenses, l => Assert.Null(l.ActiveUsers));
        Assert.All(overview.Report.Tools, t => Assert.Null(t.UsersUsing));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.Unauthorized)]
    public async Task GraphDenied_IsConsentRequired(HttpStatusCode status)
    {
        _factory.LicenseGraph.Failures["/subscribedSkus"] = status;
        var org = await SeedAsync(_factory, $"Sin consentimiento {status}");

        var run = (await RunToEndAsync(_factory.CreateClientAs(TestUser.Operator()), org.Id)).LatestRun!;

        Assert.Equal(LicenseInsightRunStatus.ConsentRequired, run.Status);
        Assert.Contains("consentimiento", run.Error);
        Assert.DoesNotContain("ana@contoso.com", run.Error); // never Graph's message
    }

    [Fact]
    public async Task TokenWithoutConsent_IsConsentRequired_AndOtherGraphErrorsFail()
    {
        var denied = await SeedAsync(_factory, "Token denegado");
        var deniedTenant = denied.PartnerCenterTenantId!.Value;
        _factory.LicenseTokens.Failure = t => t == deniedTenant
            ? LicenseInsightGraphException.FromToken(new AuthenticationFailedException("AADSTS7000215: Invalid client secret provided"))
            : null;
        var op = _factory.CreateClientAs(TestUser.Operator());

        var run = (await RunToEndAsync(op, denied.Id)).LatestRun!;
        Assert.Equal(LicenseInsightRunStatus.Failed, run.Status); // not a consent code: credential problem, generic failure

        _factory.LicenseTokens.Failure = t => t == deniedTenant
            ? LicenseInsightGraphException.FromToken(new AuthenticationFailedException("AADSTS700016: Application not found in the directory"))
            : null;
        Assert.Equal(LicenseInsightRunStatus.ConsentRequired, (await RunToEndAsync(op, denied.Id)).LatestRun!.Status);

        _factory.LicenseTokens.Failure = null;
        _factory.LicenseGraph.Failures["/users"] = HttpStatusCode.ServiceUnavailable;
        var unavailable = await SeedAsync(_factory, "Graph caído");
        Assert.Equal(LicenseInsightRunStatus.Failed, (await RunToEndAsync(op, unavailable.Id)).LatestRun!.Status);
    }

    [Fact]
    public async Task Permissions_PartnerOnly_RelaunchNeedsManageOrganizations()
    {
        var tenant = Guid.NewGuid();
        var org = await SeedAsync(_factory, "Permisos", tenant);
        var customer = _factory.CreateClientAs(TestUser.FromCustomerTenant(tenant));
        var finance = _factory.CreateClientAs(TestUser.Finance());
        var admin = _factory.CreateClientAs(TestUser.Admin());
        var anonymous = _factory.CreateClient();
        var url = $"/api/v1/organizations/{org.Id}/license-insight";

        Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.PostAsync(url + "/runs", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await finance.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await finance.PostAsync(url + "/runs", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await admin.PostAsync(url + "/runs", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/v1/organizations/{Guid.NewGuid()}/license-insight")).StatusCode);
    }

    [Fact]
    public async Task Relaunch_Conflicts_NotLinkedInactiveAndAlreadyRunning()
    {
        var op = _factory.CreateClientAs(TestUser.Operator());
        var unlinked = await SeedAsync(_factory, "Sin tenant", linked: false);
        var suspended = await SeedAsync(_factory, "Suspendida", status: OrganizationStatus.Suspended);
        var busy = await SeedAsync(_factory, "Ocupada");
        await _factory.WithDbAsync(db =>
        {
            db.LicenseInsightRuns.Add(new LicenseInsightRun { OrganizationId = busy.Id, Period = "D30", Status = LicenseInsightRunStatus.Running, StartedAt = DateTimeOffset.UtcNow });
            return db.SaveChangesAsync();
        });

        async Task<string?> CodeAsync(Guid id)
        {
            var response = await op.PostAsync($"/api/v1/organizations/{id}/license-insight/runs", null);
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<ProblemDetails>(Json))!.Extensions["code"]?.ToString();
        }

        Assert.Equal(LicenseInsightEndpoints.CodeNotLinked, await CodeAsync(unlinked.Id));
        Assert.Equal(LicenseInsightEndpoints.CodeOrganizationInactive, await CodeAsync(suspended.Id));
        Assert.Equal(LicenseInsightEndpoints.CodeAlreadyRunning, await CodeAsync(busy.Id));
    }

    [Fact]
    public async Task Isolation_ACustomerNeverSeesAnotherCustomersInsight()
    {
        var memberA = Guid.NewGuid();
        var tenantA = Guid.NewGuid();
        var orgA = await SeedAsync(_factory, "Cliente A", tenantA, memberA);
        var orgB = await SeedAsync(_factory, "Cliente B", null, Guid.NewGuid());
        await _factory.WithDbAsync(async db =>
        {
            foreach (var org in new[] { orgA, orgB })
            {
                var run = new LicenseInsightRun { OrganizationId = org.Id, Period = "D30", Status = LicenseInsightRunStatus.Succeeded };
                db.LicenseInsightRuns.Add(run);
                await db.SaveChangesAsync();
                db.LicenseInsightUsers.Add(new LicenseInsightUser { RunId = run.Id, OrganizationId = org.Id, UserPrincipalName = $"u@{org.Name}", Department = "IT" });
                db.LicenseInsightLicenses.Add(new LicenseInsightLicense { RunId = run.Id, OrganizationId = org.Id, SkuId = Guid.NewGuid(), SkuPartNumber = "SPB", DisplayName = "SPB" });
            }
            return await db.SaveChangesAsync();
        });
        var customerA = new Caller(memberA, tenantA, IsHomeTenant: false);

        // EF query filters (SQLite and PostgreSQL).
        using (var scope = _factory.Services.CreateScope())
        {
            var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<AppDbContext>>();
            await using var db = new AppDbContext(options, customerA, TimeProvider.System);
            Assert.Equal([orgA.Id], await db.LicenseInsightRuns.Select(r => r.OrganizationId).Distinct().ToListAsync());
            Assert.Equal([orgA.Id], await db.LicenseInsightUsers.Select(r => r.OrganizationId).Distinct().ToListAsync());
            Assert.Equal([orgA.Id], await db.LicenseInsightLicenses.Select(r => r.OrganizationId).Distinct().ToListAsync());
        }

        // Row-Level Security (PostgreSQL only): raw SQL with no WHERE on the organization still sees only orgA.
        if (ApiFactory.UsesPostgres)
        {
            await using var db = new AppDbContext(
                new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(_factory.ApplicationConnectionString).Options, customerA, TimeProvider.System);
            foreach (var table in new[] { "license_insight_runs", "license_insight_users", "license_insight_licenses" })
            {
#pragma warning disable EF1002 // Constant table names of this test only.
                var orgs = await db.Database.SqlQueryRaw<Guid>($"SELECT DISTINCT \"OrganizationId\" AS \"Value\" FROM {table}").ToListAsync();
#pragma warning restore EF1002
                Assert.Equal([orgA.Id], orgs);
            }
            await using var plain = new NpgsqlConnection(_factory.ApplicationConnectionString);
            await plain.OpenAsync();
            await using var count = new NpgsqlCommand("SELECT count(*) FROM license_insight_users", plain);
            Assert.Equal(0L, (long)(await count.ExecuteScalarAsync())!);
        }
    }
}

/// <summary>LICENSE-INSIGHT-01: everything stays off without LicenseInsight:Enabled (the default).</summary>
public sealed class LicenseInsightDisabledTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public LicenseInsightDisabledTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public async Task FlagOff_EndpointsAnswer404_AndGraphIsNeverCalled()
    {
        var org = await LicenseInsightApiTests.SeedAsync(_factory, "Apagado");
        var admin = _factory.CreateClientAs(TestUser.Admin());

        var get = await admin.GetAsync($"/api/v1/organizations/{org.Id}/license-insight");
        var post = await admin.PostAsync($"/api/v1/organizations/{org.Id}/license-insight/runs", null);

        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), (get.StatusCode, post.StatusCode));
        Assert.Equal(0, await _factory.WithDbAsync(db => db.LicenseInsightRuns.CountAsync()));
        Assert.Empty(_factory.LicenseGraph.Requests);
        Assert.Empty(_factory.LicenseTokens.Tenants);
    }
}

/// <summary>LICENSE-INSIGHT-01: the weekly job covers Active organizations with an active portal, once per week.</summary>
public sealed class LicenseInsightScheduleTests : IDisposable
{
    // Monday 05:00 UTC, before the 11:00 window; the worker's first check (at start-up) queues nothing.
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 11, 30, 5, 0, 0, TimeSpan.Zero));
    private readonly ApiFactory _factory;

    public LicenseInsightScheduleTests() => _factory = new ApiFactory
    {
        Clock = _clock,
        Settings = new() { ["LicenseInsight:Enabled"] = "true", ["LicenseInsight:Schedule:CheckInterval"] = "7.00:00:00" },
    };

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Weekly_QueuesActiveOrganizationsWithAnActivePortal_OncePerWeek()
    {
        var eligible = await LicenseInsightApiTests.SeedAsync(_factory, "Con portal", member: Guid.NewGuid());
        await LicenseInsightApiTests.SeedAsync(_factory, "Sin uso");
        await LicenseInsightApiTests.SeedAsync(_factory, "Suspendida", member: Guid.NewGuid(), status: OrganizationStatus.Suspended);
        await LicenseInsightApiTests.SeedAsync(_factory, "Sin tenant", member: Guid.NewGuid(), linked: false);

        var early = await _factory.WithServicesAsync((sp, db) => sp.GetRequiredService<LicenseInsightService>().QueueScheduledAsync(db, default));
        _clock.Advance(TimeSpan.FromHours(7));
        var first = await _factory.WithServicesAsync((sp, db) => sp.GetRequiredService<LicenseInsightService>().QueueScheduledAsync(db, default));
        var again = await _factory.WithServicesAsync((sp, db) => sp.GetRequiredService<LicenseInsightService>().QueueScheduledAsync(db, default));

        Assert.Equal((0, 1, 0), (early, first, again));
        var run = await _factory.WithDbAsync(db => db.LicenseInsightRuns.SingleAsync());
        Assert.Equal((eligible.Id, LicenseInsightTrigger.Scheduled, LicenseInsightRunStatus.Pending), (run.OrganizationId, run.Trigger, run.Status));
        Assert.Equal(LicenseInsightService.ScheduleKey(eligible.Id, _clock.GetUtcNow()), run.ScheduleKey);
    }
}
