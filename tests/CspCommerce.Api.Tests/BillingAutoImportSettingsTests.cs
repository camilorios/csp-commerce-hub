using System.Net;
using System.Net.Http.Json;
using CspCommerce.Api.Billing;
using CspCommerce.Api.Domain;
using CspCommerce.Api.PartnerCenter;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Tests;

/// <summary>
/// ADMIN-AUTOIMPORT-01: Finance switches the monthly import from the console. The stored setting prevails over
/// Billing:AutoImport:Enabled, the scheduler follows it without a restart, and every change is audited with its previous
/// and new value under optimistic concurrency. Partner Center and Graph are the simulator.
/// </summary>
public sealed class BillingAutoImportSettingsTests : IDisposable
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;
    private const string Status = "/api/v1/billing/import-runs";
    private const string Schedule = "/api/v1/billing/import-runs/schedule";

    // 9 Nov 2026, 13:00 UTC: inside the default window (day 9, 12:00 UTC) for the October invoice.
    private static readonly DateTimeOffset InWindow = new(2026, 11, 9, 13, 0, 0, TimeSpan.Zero);

    private readonly List<ApiFactory> _factories = [];
    private readonly TestUser _finance = TestUser.Finance();

    public void Dispose() => _factories.ForEach(f => f.Dispose());

    private ApiFactory Create(Dictionary<string, string>? settings = null, DateTimeOffset? now = null)
    {
        var factory = new ApiFactory { Settings = settings ?? [], Clock = new SettableTimeProvider(now ?? InWindow) };
        _factories.Add(factory);
        return factory;
    }

    private static PcInvoice Invoice(string id, DateTimeOffset date) =>
        new(id, date, new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 10, 31, 0, 0, 0, TimeSpan.Zero), 90m, "USD", "Recurring", "invoice");

    private static async Task<BillingAutoImportStatusDto> PutAsync(HttpClient client, bool? enabled, Guid? stamp, int? day = null)
    {
        var response = await client.PutAsJsonAsync(Schedule, new UpdateBillingAutoImportSettingsRequest(enabled, day, stamp), Json);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<BillingAutoImportStatusDto>(Json))!;
    }

    [Fact]
    public async Task TurningItOnFromTheConsole_StartsTheScheduledImport_WithoutARestart()
    {
        // Off in configuration (the default); the scheduler still checks the console setting every interval.
        var factory = Create(new() { ["Billing:AutoImport:CheckInterval"] = "00:00:00.200" });
        factory.PartnerCenter.Invoices.Add(Invoice(BillingFixtures.Invoice, new DateTimeOffset(2026, 11, 8, 0, 0, 0, TimeSpan.Zero)));
        var finance = factory.CreateClientAs(_finance);

        var before = await finance.GetFromJsonAsync<BillingAutoImportStatusDto>(Status, Json);
        Assert.False(before!.Enabled);
        Assert.Equal(BillingSettingSource.Configuration, before.EnabledSource);
        Assert.Null(before.SettingsConcurrencyStamp);
        await Task.Delay(600); // several scheduler checks
        Assert.Empty(await factory.WithDbAsync(db => db.BillingImportRuns.ToListAsync()));

        var after = await PutAsync(finance, enabled: true, stamp: null);
        Assert.True(after.Enabled);
        Assert.Equal(BillingSettingSource.Console, after.EnabledSource);
        Assert.False(after.ConfigurationEnabled);
        Assert.False(after.PublishStatements); // never exposed: stays in configuration
        Assert.NotNull(after.SettingsConcurrencyStamp);
        Assert.Equal(_finance.ObjectId, after.SettingsUpdatedBy);

        for (var i = 0; i < 300 && !await factory.WithDbAsync(db => db.BillingImportRuns.AnyAsync(r => r.Status != BillingImportStatus.Running)); i++)
        {
            await Task.Delay(50);
        }
        var run = Assert.Single(await factory.WithDbAsync(db => db.BillingImportRuns.AsNoTracking().ToListAsync()));
        Assert.Equal(BillingImportTrigger.Scheduled, run.Trigger);
        Assert.NotEqual(BillingImportStatus.Running, run.Status);
    }

    [Fact]
    public async Task TurningItOffFromTheConsole_PrevailsOverTheConfiguration()
    {
        var factory = Create(new() { ["Billing:AutoImport:Enabled"] = "true", ["Billing:AutoImport:CheckInterval"] = "00:00:00.200" }, InWindow.AddHours(-2));
        var clock = (SettableTimeProvider)factory.Clock!;
        factory.PartnerCenter.Invoices.Add(Invoice(BillingFixtures.Invoice, new DateTimeOffset(2026, 11, 8, 0, 0, 0, TimeSpan.Zero)));
        var finance = factory.CreateClientAs(_finance);

        var status = await PutAsync(finance, enabled: false, stamp: null);
        Assert.False(status.Enabled);
        Assert.True(status.ConfigurationEnabled);
        Assert.Equal(BillingSettingSource.Console, status.EnabledSource);
        Assert.Null(status.NextAttemptAt);

        clock.Now = InWindow;
        await Task.Delay(800);
        Assert.Empty(await factory.WithDbAsync(db => db.BillingImportRuns.ToListAsync()));
        Assert.Equal(0, factory.PartnerCenter.Requests.Count(r => r.PathAndQuery.Contains("/invoices", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Changes_AreAudited_WithPreviousAndNewValue_AndUseOptimisticConcurrency()
    {
        var factory = Create(now: new DateTimeOffset(2026, 11, 5, 10, 0, 0, TimeSpan.Zero));
        var finance = factory.CreateClientAs(_finance);
        var adminUser = TestUser.Admin();
        var admin = factory.CreateClientAs(adminUser);

        var first = await PutAsync(finance, enabled: true, stamp: null, day: 15);
        Assert.Equal((true, 15, BillingSettingSource.Console), (first.Enabled, first.DayOfMonth, first.DayOfMonthSource));
        Assert.Equal(new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero), first.NextAttemptAt);

        // A second "first save" (no stamp) and a stale stamp are refused: someone else changed it.
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PutAsJsonAsync(Schedule, new UpdateBillingAutoImportSettingsRequest(false, null, null), Json)).StatusCode);
        var second = await PutAsync(admin, enabled: false, stamp: first.SettingsConcurrencyStamp, day: 15);
        Assert.NotEqual(first.SettingsConcurrencyStamp, second.SettingsConcurrencyStamp);
        Assert.Equal(HttpStatusCode.Conflict, (await finance.PutAsJsonAsync(Schedule, new UpdateBillingAutoImportSettingsRequest(true, null, first.SettingsConcurrencyStamp), Json)).StatusCode);

        // Null returns both settings to the configuration.
        var reset = await PutAsync(finance, enabled: null, stamp: second.SettingsConcurrencyStamp);
        Assert.Equal((false, 9, BillingSettingSource.Configuration, BillingSettingSource.Configuration),
            (reset.Enabled, reset.DayOfMonth, reset.EnabledSource, reset.DayOfMonthSource));

        var changes = await factory.WithDbAsync(db => db.BillingSettingChanges.AsNoTracking().OrderBy(c => c.Id).ToListAsync());
        Assert.Equal(
            [
                ("AutoImportEnabled", null, "true", _finance.ObjectId),
                ("AutoImportDayOfMonth", null, "15", _finance.ObjectId),
                ("AutoImportEnabled", "true", "false", (Guid?)adminUser.ObjectId),
                ("AutoImportEnabled", "false", null, _finance.ObjectId),
                ("AutoImportDayOfMonth", "15", null, _finance.ObjectId),
            ],
            changes.Select(c => (c.Setting, c.OldValue, c.NewValue, c.ActorObjectId)).ToList());
        Assert.All(changes, c => Assert.Equal(new DateTimeOffset(2026, 11, 5, 10, 0, 0, TimeSpan.Zero), c.OccurredAt));
        // The generic audit trail records the row too (who and when).
        var audit = await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking().Where(a => a.EntityType == nameof(BillingSettings)).ToListAsync());
        Assert.Equal(3, audit.Count);
        Assert.Contains(audit, a => a.Action == "Created" && a.ActorObjectId == _finance.ObjectId);
    }

    [Fact]
    public async Task OnlyFinance_CanChangeIt_AndTheDayIsValidated()
    {
        var factory = Create();
        var request = new UpdateBillingAutoImportSettingsRequest(true, null, null);
        Assert.Equal(HttpStatusCode.Forbidden, (await factory.CreateClientAs(TestUser.Operator()).PutAsJsonAsync(Schedule, request, Json)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await factory.CreateClientAs(TestUser.Customer()).PutAsJsonAsync(Schedule, request, Json)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await factory.CreateClientAs(_finance).PutAsJsonAsync(Schedule, new UpdateBillingAutoImportSettingsRequest(true, 29, null), Json)).StatusCode);
        Assert.Empty(await factory.WithDbAsync(db => db.BillingSettings.ToListAsync()));
        Assert.True((await PutAsync(factory.CreateClientAs(TestUser.Admin()), enabled: true, stamp: null)).Enabled);
    }

    [Fact]
    public async Task CannotBeTurnedOn_WithoutGraph()
    {
        var factory = Create(new() { ["Billing:Enabled"] = "false" });
        var finance = factory.CreateClientAs(_finance);
        Assert.Equal(HttpStatusCode.Conflict, (await finance.PutAsJsonAsync(Schedule, new UpdateBillingAutoImportSettingsRequest(true, null, null), Json)).StatusCode);
        var off = await PutAsync(finance, enabled: false, stamp: null);
        Assert.False(off.Enabled);
        Assert.False(off.GraphEnabled);
    }
}
