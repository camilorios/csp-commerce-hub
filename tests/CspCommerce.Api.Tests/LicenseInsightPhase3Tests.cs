using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CspCommerce.Api.Domain;
using CspCommerce.Api.LicenseInsight;
using CspCommerce.Api.Organizations;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace CspCommerce.Api.Tests;

/// <summary>
/// LICENSE-INSIGHT-01 (phase 3): the state of each customer's license insight in «Portales de autoservicio» (the tab and the
/// column of the customers list): latest successful read with its cut-off date, in progress, ConsentRequired, Failed or no
/// runs; one aggregated query per page (no N+1), only for partner staff and only with the flag on.
/// </summary>
public sealed class LicenseInsightPhase3Tests : IDisposable
{
    private static readonly JsonSerializerOptions Json = HttpClientJson.Options;

    private static readonly DateTimeOffset Monday = new(2026, 11, 23, 11, 0, 0, TimeSpan.Zero);

    private readonly ApiFactory _factory = new()
    {
        Settings = new() { ["LicenseInsight:Enabled"] = "true", ["LicenseInsight:Schedule:Enabled"] = "false" },
    };

    public void Dispose() => _factory.Dispose();

    /// <summary>A run written directly (no Graph): created at <paramref name="createdAt"/>, finished one minute later unless active.</summary>
    private Task<LicenseInsightRun> AddRunAsync(Guid organizationId, LicenseInsightRunStatus status, DateTimeOffset createdAt, DateOnly? cutoff = null) =>
        _factory.WithDbAsync(async db =>
        {
            var active = status is LicenseInsightRunStatus.Pending or LicenseInsightRunStatus.Running;
            var run = new LicenseInsightRun
            {
                OrganizationId = organizationId,
                Status = status,
                Trigger = LicenseInsightTrigger.Manual,
                Period = "D30",
                StartedAt = status == LicenseInsightRunStatus.Pending ? null : createdAt,
                CompletedAt = active ? null : createdAt.AddMinutes(1),
                ReportRefreshDate = cutoff,
                Error = status == LicenseInsightRunStatus.Failed ? "Graph respondió 503." : null,
            };
            db.LicenseInsightRuns.Add(run);
            await db.SaveChangesAsync();
            // CreatedAt is stamped on insert; the test fixes it to order the runs.
            run.CreatedAt = createdAt;
            await db.SaveChangesAsync();
            return run;
        });

    private sealed record Seeded(Organization Ok, Organization FailedAfterOk, Organization Consent, Organization Running, Organization None,
        LicenseInsightRun OkRun, LicenseInsightRun OlderOkRun, LicenseInsightRun FailedRun);

    private async Task<Seeded> SeedAsync()
    {
        var ok = await LicenseInsightApiTests.SeedAsync(_factory, "LI3 Alfa");
        var failedAfterOk = await LicenseInsightApiTests.SeedAsync(_factory, "LI3 Beta");
        var consent = await LicenseInsightApiTests.SeedAsync(_factory, "LI3 Gamma");
        var running = await LicenseInsightApiTests.SeedAsync(_factory, "LI3 Delta");
        var none = await LicenseInsightApiTests.SeedAsync(_factory, "LI3 Epsilon");

        await AddRunAsync(ok.Id, LicenseInsightRunStatus.Failed, Monday.AddDays(-14));
        var okRun = await AddRunAsync(ok.Id, LicenseInsightRunStatus.Succeeded, Monday, new DateOnly(2026, 11, 21));
        var olderOk = await AddRunAsync(failedAfterOk.Id, LicenseInsightRunStatus.Succeeded, Monday.AddDays(-7), new DateOnly(2026, 11, 14));
        var failed = await AddRunAsync(failedAfterOk.Id, LicenseInsightRunStatus.Failed, Monday);
        await AddRunAsync(consent.Id, LicenseInsightRunStatus.ConsentRequired, Monday);
        await AddRunAsync(running.Id, LicenseInsightRunStatus.Succeeded, Monday.AddDays(-7), new DateOnly(2026, 11, 14));
        await AddRunAsync(running.Id, LicenseInsightRunStatus.Running, Monday);
        return new Seeded(ok, failedAfterOk, consent, running, none, okRun, olderOk, failed);
    }

    private static void AssertStates(Seeded s, Func<Guid, LicenseInsightStatusDto?> of)
    {
        var ok = of(s.Ok.Id)!;
        Assert.Equal((LicenseInsightState.Succeeded, s.OkRun.Id), (ok.State, ok.LatestRunId));
        Assert.Equal(new DateOnly(2026, 11, 21), ok.LastSucceededReportRefreshDate);
        Assert.Equal(Monday.AddMinutes(1), ok.LastSucceededAt);

        // The latest run failed: the state says so and the previous successful read is still there with its cut-off date.
        var failed = of(s.FailedAfterOk.Id)!;
        Assert.Equal((LicenseInsightState.Failed, s.FailedRun.Id), (failed.State, failed.LatestRunId));
        Assert.Equal(new DateOnly(2026, 11, 14), failed.LastSucceededReportRefreshDate);
        Assert.Equal(Monday.AddDays(-7).AddMinutes(1), failed.LastSucceededAt);

        var consent = of(s.Consent.Id)!;
        Assert.Equal((LicenseInsightState.ConsentRequired, (DateOnly?)null, (DateTimeOffset?)null),
            (consent.State, consent.LastSucceededReportRefreshDate, consent.LastSucceededAt));

        var running = of(s.Running.Id)!;
        Assert.Equal((LicenseInsightState.InProgress, (DateTimeOffset?)null), (running.State, running.LatestCompletedAt));
        Assert.Equal(new DateOnly(2026, 11, 14), running.LastSucceededReportRefreshDate);

        Assert.Equal(new LicenseInsightStatusDto(LicenseInsightState.NoRuns), of(s.None.Id));
    }

    [Fact]
    public async Task PortalsTab_ShowsEachCustomersInsightState_WithItsLastSuccessfulReadAndCutoff()
    {
        var s = await SeedAsync();

        var overview = await _factory.CreateClientAs(TestUser.Finance())
            .GetFromJsonAsync<SelfServicePortalOverviewDto>("/api/v1/self-service-portals?search=LI3&pageSize=100", Json);

        Assert.Equal(5, overview!.Customers.Items.Count);
        AssertStates(s, id => overview.Customers.Items.Single(p => p.OrganizationId == id).LicenseInsight);
    }

    [Fact]
    public async Task CustomersList_ShowsTheSameStateInThePortalColumn()
    {
        var s = await SeedAsync();

        var list = await _factory.CreateClientAs(TestUser.Operator())
            .GetFromJsonAsync<PagedResult<OrganizationDto>>("/api/v1/organizations?search=LI3&pageSize=100", Json);

        Assert.Equal(5, list!.Items.Count);
        AssertStates(s, id => list.Items.Single(o => o.Id == id).LicenseInsight);
    }

    [Fact]
    public async Task Relaunch_TurnsTheStateInProgress_ThenSucceededWithTheCutoff()
    {
        var org = await LicenseInsightApiTests.SeedAsync(_factory, "LI3 Relanzar");
        var op = _factory.CreateClientAs(TestUser.Operator());
        var url = "/api/v1/self-service-portals?search=LI3%20Relanzar";
        Assert.Equal(LicenseInsightState.NoRuns, (await op.GetFromJsonAsync<SelfServicePortalOverviewDto>(url, Json))!.Customers.Items.Single().LicenseInsight!.State);

        // The existing POST …/license-insight/runs (ManageOrganizations), the one «Relanzar insight» calls.
        Assert.Equal(HttpStatusCode.Accepted, (await op.PostAsync($"/api/v1/organizations/{org.Id}/license-insight/runs", null)).StatusCode);
        LicenseInsightStatusDto? state = null;
        for (var i = 0; i < 200; i++)
        {
            state = (await op.GetFromJsonAsync<SelfServicePortalOverviewDto>(url, Json))!.Customers.Items.Single().LicenseInsight!;
            if (state.State != LicenseInsightState.InProgress)
            {
                break;
            }
            await Task.Delay(50);
        }

        Assert.Equal(LicenseInsightState.Succeeded, state!.State);
        Assert.Equal(new DateOnly(2026, 11, 28), state.LastSucceededReportRefreshDate);
        Assert.NotNull(state.LastSucceededAt);
        // FinanceAnalyst sees the state but cannot relaunch: the endpoint keeps its policy.
        Assert.Equal(HttpStatusCode.Forbidden,
            (await _factory.CreateClientAs(TestUser.Finance()).PostAsync($"/api/v1/organizations/{org.Id}/license-insight/runs", null)).StatusCode);
    }

    [Fact]
    public async Task CustomerUsers_NeverGetTheInsightStateInTheirOrganizationsList()
    {
        var tenant = Guid.NewGuid();
        var customer = TestUser.FromCustomerTenant(tenant);
        var org = await LicenseInsightApiTests.SeedAsync(_factory, "LI3 Cliente", tenant, customer.ObjectId);
        await AddRunAsync(org.Id, LicenseInsightRunStatus.Failed, Monday);

        var list = await _factory.CreateClientAs(customer).GetFromJsonAsync<PagedResult<OrganizationDto>>("/api/v1/organizations", Json);

        var mine = Assert.Single(list!.Items);
        Assert.Null(mine.LicenseInsight);
        Assert.Null(mine.Portal);
    }

    [Fact]
    public async Task Reader_UsesOneQueryForTheWholePage()
    {
        var s = await SeedAsync();
        var counter = new CommandCounter();
        using var scope = _factory.Services.CreateScope();
        var options = new DbContextOptionsBuilder<AppDbContext>(scope.ServiceProvider.GetRequiredService<DbContextOptions<AppDbContext>>())
            .AddInterceptors(counter).Options;
        await using var db = new AppDbContext(options, new SystemActor(), TimeProvider.System);
        var reader = scope.ServiceProvider.GetRequiredService<LicenseInsightStatusReader>();

        var states = await reader.LoadAsync(db, [s.Ok.Id, s.FailedAfterOk.Id, s.Consent.Id, s.Running.Id, s.None.Id], default);

        Assert.Equal(1, counter.Count);
        AssertStates(s, id => states[id]);
    }

    [Fact]
    public void PostgresQuery_IsASingleTranslatedStatement()
    {
        // Translation only (no connection): PostgreSQL picks the latest runs of every organization in one statement.
        using var db = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseNpgsql("Host=localhost;Database=translation-only").Options, new SystemActor(), TimeProvider.System);

        var sql = LicenseInsightStatusReader.LatestPerOrganizationQuery(db, [Guid.NewGuid(), Guid.NewGuid()]).ToQueryString();

        Assert.Contains("license_insight_runs", sql, StringComparison.Ordinal);
        Assert.Contains("GROUP BY", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ROW_NUMBER() OVER(PARTITION BY", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("license_insight_users", sql, StringComparison.Ordinal);
    }

    private sealed class CommandCounter : DbCommandInterceptor
    {
        public int Count;

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Count);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}

/// <summary>LICENSE-INSIGHT-01 (phase 3): with the flag off (the default) the lists carry no insight state at all.</summary>
public sealed class LicenseInsightPhase3DisabledTests : IClassFixture<ApiFactory>
{
    private static readonly JsonSerializerOptions Json = HttpClientJson.Options;

    private readonly ApiFactory _factory;

    public LicenseInsightPhase3DisabledTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public async Task FlagOff_ListsHaveNoInsightState()
    {
        await LicenseInsightApiTests.SeedAsync(_factory, "LI3 Apagado");
        var admin = _factory.CreateClientAs(TestUser.Admin());

        var portals = await admin.GetFromJsonAsync<SelfServicePortalOverviewDto>("/api/v1/self-service-portals?search=LI3%20Apagado", Json);
        var list = await admin.GetFromJsonAsync<PagedResult<OrganizationDto>>("/api/v1/organizations?search=LI3%20Apagado", Json);

        Assert.Null(Assert.Single(portals!.Customers.Items).LicenseInsight);
        Assert.Null(Assert.Single(list!.Items).LicenseInsight);
    }
}
