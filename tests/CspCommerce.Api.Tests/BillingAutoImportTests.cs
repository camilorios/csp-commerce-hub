using System.Net;
using System.Net.Http.Json;
using CspCommerce.Api.Billing;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Operations;
using CspCommerce.Api.PartnerCenter;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CspCommerce.Api.Tests;

/// <summary>
/// Monthly import (Billing:AutoImport) against the Partner Center and Graph simulator: discovery, idempotency, run
/// log, manual relaunch, and the statement reaching the customer's self-service.
/// </summary>
public sealed class BillingAutoImportTests : IDisposable
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;

    // 9 Nov 2026, 13:00 UTC: inside the default window (day 9, 12:00 UTC) for the October invoice.
    private static readonly DateTimeOffset InWindow = new(2026, 11, 9, 13, 0, 0, TimeSpan.Zero);

    private readonly List<ApiFactory> _factories = [];
    private readonly TestUser _finance = TestUser.Finance();
    private readonly TestUser _customerA = TestUser.Customer();

    public void Dispose() => _factories.ForEach(f => f.Dispose());

    private ApiFactory Create(Dictionary<string, string>? settings = null, DateTimeOffset? now = null)
    {
        var factory = new ApiFactory { Settings = settings ?? [], Clock = new SettableTimeProvider(now ?? InWindow) };
        _factories.Add(factory);
        return factory;
    }

    private static Dictionary<string, string> Scheduled(bool publish = false) => new()
    {
        ["Billing:AutoImport:Enabled"] = "true",
        ["Billing:AutoImport:CheckInterval"] = "00:00:00.200",
        ["Billing:AutoImport:PublishStatements"] = publish ? "true" : "false",
    };

    private static object Record(Guid tenant, string name, decimal subtotal) => new
    {
        CustomerId = tenant.ToString(),
        CustomerName = name,
        InvoiceNumber = BillingFixtures.Invoice,
        ProductId = "CFQ7TTC0LH18",
        SkuId = "0001",
        AvailabilityId = "CFQ7TTC0K971",
        ProductName = "Microsoft 365 Business Basic",
        ChargeType = "new",
        UnitPrice = 6m,
        EffectiveUnitPrice = 6m,
        BillableQuantity = 10m,
        Subtotal = subtotal,
        TaxTotal = 0m,
        Total = subtotal,
        Currency = "USD",
        ChargeStartDate = "2026-10-01T00:00:00Z",
        ChargeEndDate = "2026-10-31T00:00:00Z",
        ReferenceId = new { osId = "ab12Cdef", id = "ab12CdefGiJ3", v = 2 },
    };

    private async Task<Guid> SeedAsync(ApiFactory factory)
    {
        var orgA = await factory.SeedOrganizationAsync("Cliente A", (_customerA.ObjectId, OrganizationRole.CustomerAdmin));
        await factory.WithDbAsync(async db =>
        {
            (await db.Organizations.FindAsync(orgA.Id))!.PartnerCenterTenantId = BillingFixtures.TenantA;
            db.CatalogItems.Add(new CatalogItem
            {
                Sku = "BB-M",
                Name = "Business Basic",
                Category = new ProductCategory { Name = "M365", Slug = "m365" },
                CostUsd = 6m,
                DefaultMarginPercent = 20m,
                PartnerCenterProductId = "CFQ7TTC0LH18",
                PartnerCenterSkuId = "0001",
            });
            return await db.SaveChangesAsync();
        });
        factory.PartnerCenter.ReconciliationRecords.AddRange([Record(BillingFixtures.TenantA, "Cliente A", 60m), Record(BillingFixtures.TenantUnsynced, "Otro", 30m)]);
        return orgA.Id;
    }

    private static PcInvoice Invoice(string id, DateTimeOffset date) =>
        new(id, date, new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 10, 31, 0, 0, 0, TimeSpan.Zero), 90m, "USD", "Recurring", "invoice");

    private static async Task<List<BillingImportRun>> WaitForRunsAsync(ApiFactory factory, Func<List<BillingImportRun>, bool> done)
    {
        for (var i = 0; i < 300; i++)
        {
            var runs = (await factory.WithDbAsync(db => db.BillingImportRuns.AsNoTracking().ToListAsync())).OrderBy(r => r.StartedAt).ToList();
            if (done(runs))
            {
                return runs;
            }
            await Task.Delay(50);
        }
        throw new TimeoutException("The billing import did not finish.");
    }

    private int GraphExports(ApiFactory factory) =>
        factory.PartnerCenter.Requests.Count(r => r.Method == HttpMethod.Post && r.PathAndQuery.EndsWith("/reconciliation/billed/export", StringComparison.Ordinal));

    [Fact]
    public async Task Scheduled_ImportsTheNewInvoice_PublishesStatements_AndRunsOncePerMonth()
    {
        // The host (and its scheduler, whose first check is immediate) starts with the first database access of the seed.
        // Before, the clock was already inside the window: under CPU load the scheduler asked Partner Center for invoices
        // before the test registered them, closed today's attempt as NoNewInvoices and the test failed. Now nothing is due
        // until the seed is complete and the clock enters the window, however slow the machine is.
        var factory = Create(Scheduled(publish: true), now: InWindow.AddHours(-2));
        var clock = (SettableTimeProvider)factory.Clock!;
        var orgA = await SeedAsync(factory);
        factory.PartnerCenter.Invoices.Add(Invoice(BillingFixtures.Invoice, new DateTimeOffset(2026, 11, 8, 0, 0, 0, TimeSpan.Zero)));
        factory.PartnerCenter.Invoices.Add(Invoice("D000000001", new DateTimeOffset(2026, 11, 8, 0, 0, 0, TimeSpan.Zero))); // legacy: ignored
        factory.PartnerCenter.Invoices.Add(Invoice("G000000001", new DateTimeOffset(2026, 6, 8, 0, 0, 0, TimeSpan.Zero)));  // too old: ignored
        _ = factory.CreateClientAs(_finance);
        await Task.Delay(500); // several scheduler ticks (every 200 ms)
        Assert.Empty(await factory.WithDbAsync(db => db.BillingImportRuns.ToListAsync())); // before the window: nothing ran
        clock.Now = InWindow;

        var runs = await WaitForRunsAsync(factory, r => r.Any(x => x.Status != BillingImportStatus.Running));
        var run = Assert.Single(runs);
        Assert.Equal(BillingImportTrigger.Scheduled, run.Trigger);
        Assert.True(run.Status == BillingImportStatus.Succeeded, $"{run.Status}: {run.Error} {run.Details}");
        Assert.Equal("2026-10", run.Period);
        Assert.Equal("2026-10@2026-11-09", run.ScheduleKey);
        Assert.Equal((1, 1, 0, 0, 1, 1), (run.InvoicesFound, run.InvoicesImported, run.InvoicesSkipped, run.InvoicesFailed, run.StatementsGenerated, run.StatementsPublished));
        Assert.Contains("G016907411: importada, 2 líneas", run.Details);

        var invoice = await factory.WithDbAsync(db => db.PartnerInvoices.SingleAsync());
        Assert.Equal(InvoiceIngestStatus.Ingested, invoice.IngestStatus);
        Assert.Equal(new DateTimeOffset(2026, 11, 8, 0, 0, 0, TimeSpan.Zero), invoice.InvoiceDate);

        // The customer sees the statement (no cost) in self-service as soon as the import publishes it.
        var mine = await factory.CreateClientAs(_customerA).GetFromJsonAsync<List<StatementDto>>($"/api/v1/organizations/{orgA}/statements", Json);
        var statement = Assert.Single(mine!);
        Assert.Equal(StatementStatus.Approved, statement.Status);
        Assert.Equal(72m, statement.Revenue);
        Assert.Null(statement.Cost);

        // More scheduler ticks this month: nothing else runs and Graph is not called again.
        await Task.Delay(1000);
        Assert.Single(await factory.WithDbAsync(db => db.BillingImportRuns.ToListAsync()));
        Assert.Equal(1, GraphExports(factory));
    }

    [Fact]
    public async Task Scheduled_IsOffByDefault()
    {
        var factory = Create();
        await SeedAsync(factory);
        factory.PartnerCenter.Invoices.Add(Invoice(BillingFixtures.Invoice, InWindow));
        var status = await factory.CreateClientAs(_finance).GetFromJsonAsync<BillingAutoImportStatusDto>("/api/v1/billing/import-runs", Json);

        await Task.Delay(500);
        Assert.False(status!.Enabled);
        Assert.Null(status.NextAttemptAt);
        Assert.False(status.PublishStatements);
        Assert.Empty(await factory.WithDbAsync(db => db.BillingImportRuns.ToListAsync()));
        Assert.Equal(0, GraphExports(factory));
    }

    [Fact]
    public async Task Scheduler_WaitsForTheWindow_AndTakesOneAttemptPerDay()
    {
        var clock = new SettableTimeProvider(new DateTimeOffset(2026, 11, 5, 10, 0, 0, TimeSpan.Zero));
        var factory = new ApiFactory { Settings = new() { ["Billing:AutoImport:Enabled"] = "true", ["Billing:AutoImport:CheckInterval"] = "01:00:00" }, Clock = clock };
        _factories.Add(factory);
        _ = factory.CreateClient();

        using var scope = factory.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<BillingAutoImportService>();
        await using var db = new AppDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<AppDbContext>>(), new SystemActor(), clock);
        var instance = Guid.NewGuid();

        Assert.Null(await service.TryStartScheduledAsync(db, instance, CancellationToken.None));
        Assert.Equal(new DateTimeOffset(2026, 11, 9, 12, 0, 0, TimeSpan.Zero), await service.NextAttemptAsync(db, CancellationToken.None));

        clock.Now = InWindow;
        var first = await service.TryStartScheduledAsync(db, instance, CancellationToken.None);
        Assert.NotNull(first);
        Assert.Null(await service.TryStartScheduledAsync(db, instance, CancellationToken.None)); // already running
        await service.RunAsync(db, first.Id, CancellationToken.None);
        Assert.Equal(BillingImportStatus.NoNewInvoices, (await db.BillingImportRuns.AsNoTracking().SingleAsync()).Status);

        // Same day, another replica: the unique schedule key refuses a second attempt.
        Assert.Null(await service.TryStartScheduledAsync(db, Guid.NewGuid(), CancellationToken.None));
        Assert.Equal(new DateTimeOffset(2026, 11, 10, 12, 0, 0, TimeSpan.Zero), await service.NextAttemptAsync(db, CancellationToken.None));

        // Next day, the invoice was still missing: it tries again.
        clock.Now = InWindow.AddDays(1);
        Assert.NotNull(await service.TryStartScheduledAsync(db, instance, CancellationToken.None));
    }

    [Fact]
    public async Task ManualRun_FallsBackToRegisteredInvoices_WhenDiscoveryFails_AndIsIdempotent()
    {
        var factory = Create();
        await SeedAsync(factory);
        factory.PartnerCenter.InvoicesFailure = HttpStatusCode.Forbidden;
        var finance = factory.CreateClientAs(_finance);
        Assert.Equal(HttpStatusCode.Created, (await finance.PostAsJsonAsync("/api/v1/billing/invoices", new RegisterInvoiceRequest(BillingFixtures.Invoice), Json)).StatusCode);

        var started = await finance.PostAsync("/api/v1/billing/import-runs", null);
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        var runs = await WaitForRunsAsync(factory, r => r.All(x => x.Status != BillingImportStatus.Running));
        var run = Assert.Single(runs);
        Assert.Equal(BillingImportTrigger.Manual, run.Trigger);
        Assert.Equal(_finance.ObjectId, run.RequestedBy);
        Assert.Equal(BillingImportStatus.Succeeded, run.Status);
        Assert.Contains("HTTP 403", run.Error);                 // discovery failure is recorded…
        Assert.Contains("estados de cuenta en borrador", run.Details); // …but the registered invoice is imported (drafts, not published)
        Assert.Equal(StatementStatus.Draft, (await factory.WithDbAsync(db => db.CustomerStatements.SingleAsync())).Status);

        // Relaunch, now that Partner Center lists the invoice: already imported, nothing duplicated.
        factory.PartnerCenter.InvoicesFailure = null;
        factory.PartnerCenter.Invoices.Add(Invoice(BillingFixtures.Invoice, InWindow));
        Assert.Equal(HttpStatusCode.Accepted, (await finance.PostAsync("/api/v1/billing/import-runs", null)).StatusCode);
        runs = await WaitForRunsAsync(factory, r => r.Count == 2 && r.All(x => x.Status != BillingImportStatus.Running));
        Assert.Equal(BillingImportStatus.NoNewInvoices, runs[1].Status);
        Assert.Equal((1, 1, 0), (runs[1].InvoicesFound, runs[1].InvoicesSkipped, runs[1].InvoicesImported));
        Assert.Contains("ya importada", runs[1].Details);
        Assert.Equal(1, GraphExports(factory));
        Assert.Equal(2, await factory.WithDbAsync(db => db.ReconciliationLines.CountAsync()));

        var status = await finance.GetFromJsonAsync<BillingAutoImportStatusDto>("/api/v1/billing/import-runs", Json);
        Assert.Equal(2, status!.Runs.Count);
    }

    [Fact]
    public async Task ManualRun_RecordsAFailedIngestion()
    {
        var factory = Create();
        factory.PartnerCenter.ExportStatusAfterRunning = "failed";
        factory.PartnerCenter.Invoices.Add(Invoice(BillingFixtures.Invoice, InWindow));
        var finance = factory.CreateClientAs(_finance);

        Assert.Equal(HttpStatusCode.Accepted, (await finance.PostAsync("/api/v1/billing/import-runs", null)).StatusCode);
        var run = Assert.Single(await WaitForRunsAsync(factory, r => r.All(x => x.Status != BillingImportStatus.Running)));

        Assert.Equal(BillingImportStatus.Failed, run.Status);
        Assert.Equal(1, run.InvoicesFailed);
        Assert.Contains("G016907411: error", run.Details);
        Assert.Equal(InvoiceIngestStatus.Failed, (await factory.WithDbAsync(db => db.PartnerInvoices.SingleAsync())).IngestStatus);
    }

    [Fact]
    public async Task ManualRun_TakesOverAnInvoiceStuckIngesting_InsteadOfSkippingItForever()
    {
        // BILL-01: an older version left the invoice "Ingesting" (owned by a live instance, no progress for hours).
        var factory = Create();
        await SeedAsync(factory);
        factory.PartnerCenter.Invoices.Add(Invoice(BillingFixtures.Invoice, InWindow));
        var owner = factory.Services.GetRequiredService<AppInstance>().Id;
        await factory.WithDbAsync(db =>
        {
            db.PartnerInvoices.Add(new PartnerInvoice
            {
                InvoiceNumber = BillingFixtures.Invoice,
                IngestStatus = InvoiceIngestStatus.Ingesting,
                OwnerInstanceId = owner,
                IngestProgressAt = InWindow.AddHours(-2),
            });
            return db.SaveChangesAsync();
        });
        var finance = factory.CreateClientAs(_finance);

        Assert.Equal(HttpStatusCode.Accepted, (await finance.PostAsync("/api/v1/billing/import-runs", null)).StatusCode);
        var run = Assert.Single(await WaitForRunsAsync(factory, r => r.All(x => x.Status != BillingImportStatus.Running)));

        Assert.True(run.Status == BillingImportStatus.Succeeded, $"{run.Status}: {run.Details} {run.Error}");
        Assert.Equal(1, run.InvoicesImported);
        Assert.Equal(InvoiceIngestStatus.Ingested, (await factory.WithDbAsync(db => db.PartnerInvoices.SingleAsync())).IngestStatus);
    }

    [Fact]
    public async Task ManualRun_NeedsGraph_AndFinance()
    {
        var factory = Create(new() { ["Billing:Enabled"] = "false" });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await factory.CreateClientAs(_finance).PostAsync("/api/v1/billing/import-runs", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await factory.CreateClientAs(_customerA).PostAsync("/api/v1/billing/import-runs", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await factory.CreateClientAs(_customerA).GetAsync("/api/v1/billing/import-runs")).StatusCode);
    }

    [Fact]
    public async Task Recovery_FailsRunsOfADeadReplica_SoTheNextAttemptIsNotBlocked()
    {
        var factory = Create();
        _ = factory.CreateClient();
        var now = DateTimeOffset.UtcNow;
        var (alive, gone) = (Guid.NewGuid(), Guid.NewGuid());
        await factory.WithDbAsync(async db =>
        {
            db.WorkerInstances.Add(new WorkerInstance { Id = alive, StartedAt = now, HeartbeatAt = now });
            db.WorkerInstances.Add(new WorkerInstance { Id = gone, StartedAt = now.AddHours(-1), HeartbeatAt = now.AddMinutes(-10) });
            db.BillingImportRuns.Add(new BillingImportRun { Period = "2026-10", Trigger = BillingImportTrigger.Scheduled, StartedAt = now, OwnerInstanceId = gone, ScheduleKey = "2026-10@2026-11-09" });
            db.BillingImportRuns.Add(new BillingImportRun { Period = "2026-10", Trigger = BillingImportTrigger.Manual, StartedAt = now, OwnerInstanceId = alive });
            return await db.SaveChangesAsync();
        });

        var result = await factory.WithDbAsync(db => StartupRecovery.RecoverAsync(db, TimeProvider.System, CancellationToken.None, Guid.NewGuid()));

        Assert.Equal(1, result.ImportRuns);
        var runs = await factory.WithDbAsync(db => db.BillingImportRuns.AsNoTracking().ToListAsync());
        Assert.Equal(BillingImportStatus.Failed, runs.Single(r => r.OwnerInstanceId == gone).Status);
        Assert.Equal(BillingImportStatus.Running, runs.Single(r => r.OwnerInstanceId == alive).Status);
    }

    [Fact]
    public void Options_AreOffAndSafeByDefault()
    {
        var o = new BillingOptions();
        Assert.False(o.Enabled);
        Assert.False(o.AutoImport.Enabled);
        Assert.False(o.AutoImport.PublishStatements);
        Assert.True(o.AutoImport.GenerateDrafts);
        Assert.Equal(9, o.AutoImport.DayOfMonth);
    }
}
