using CspCommerce.Api.Domain;
using CspCommerce.Api.PartnerCenter;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.Provisioning;

/// <summary>
/// PROV-AUTO-02: the moment automatic provisioning was turned on. Only orders submitted after it (and within
/// PartnerCenter:Writes:AutoProvisionMaxOrderAgeHours) are provisioned on approval, so switching the flag on never
/// buys an order of the backlog.
/// </summary>
public static class AutoProvisionActivation
{
    public const string Key = "partner-center-auto-provision";

    /// <summary>
    /// The cutoff in force: PartnerCenter:Writes:AutoProvisionEnabledAt when configured, otherwise the recorded activation.
    /// When nothing was recorded yet the activation is recorded now (fail closed: every older order is refused).
    /// </summary>
    public static async Task<DateTimeOffset> CutoffAsync(AppDbContext db, PartnerCenterWriteOptions writes, DateTimeOffset now, CancellationToken ct)
    {
        if (writes.AutoProvisionEnabledAt is { } configured)
        {
            return configured;
        }
        return await RecordAsync(db, now, ct);
    }

    /// <summary>The cutoff without recording anything (for read-only views); null when the flag was never seen on.</summary>
    public static async Task<DateTimeOffset?> PeekAsync(AppDbContext db, PartnerCenterWriteOptions writes, CancellationToken ct) =>
        writes.AutoProvisionEnabledAt
        ?? (await db.FeatureActivations.AsNoTracking().FirstOrDefaultAsync(f => f.Key == Key, ct))?.ActivatedAt;

    /// <summary>Records the activation if absent (concurrent instances converge on the first row) and returns it.</summary>
    public static async Task<DateTimeOffset> RecordAsync(AppDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        if (await db.FeatureActivations.AsNoTracking().FirstOrDefaultAsync(f => f.Key == Key, ct) is { } existing)
        {
            return existing.ActivatedAt;
        }
        // Called before the caller changes anything, so this save only carries the activation row.
        var row = new FeatureActivation { Key = Key, ActivatedAt = now };
        db.FeatureActivations.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
            return now;
        }
        catch (DbUpdateException)
        {
            // Another instance recorded it first.
            db.Entry(row).State = EntityState.Detached;
            return (await db.FeatureActivations.AsNoTracking().SingleAsync(f => f.Key == Key, ct)).ActivatedAt;
        }
    }

    /// <summary>On start: record the activation when the flag is on, forget it when off (re-enabling starts a new cutoff).</summary>
    public static async Task SyncAsync(AppDbContext db, PartnerCenterWriteOptions writes, DateTimeOffset now, CancellationToken ct)
    {
        if (writes.AutoProvision)
        {
            await RecordAsync(db, now, ct);
            return;
        }
        var row = await db.FeatureActivations.FirstOrDefaultAsync(f => f.Key == Key, ct);
        if (row is not null)
        {
            db.FeatureActivations.Remove(row);
            await db.SaveChangesAsync(ct);
        }
    }
}

/// <summary>Records (or forgets) the AutoProvision activation when the API starts. Never blocks or stops the API.</summary>
public sealed class AutoProvisionActivationService(
    IServiceScopeFactory scopes, IOptions<PartnerCenterOptions> options, TimeProvider clock, ILogger<AutoProvisionActivationService> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        for (var attempt = 1; attempt <= 15 && !stoppingToken.IsCancellationRequested; attempt++)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var dbOptions = scope.ServiceProvider.GetRequiredService<DbContextOptions<AppDbContext>>();
                await using var db = new AppDbContext(dbOptions, new SystemActor("auto-provision-activation"), clock);
                await AutoProvisionActivation.SyncAsync(db, options.Value.Writes, clock.GetUtcNow(), stoppingToken);
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // E.g. the schema is not there yet. Approval records the activation itself when it is still missing.
                logger.LogWarning(ex, "Could not record the AutoProvision activation (attempt {Attempt})", attempt);
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(attempt, 3)), clock, stoppingToken);
            }
        }
    }
}
