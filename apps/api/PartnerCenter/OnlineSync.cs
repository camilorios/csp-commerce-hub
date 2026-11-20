using CspCommerce.Api.Domain;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Provisioning;
using CspCommerce.Api.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.PartnerCenter;

/// <summary>Next scheduled run of one sync kind, for the console (SYNC-ONLINE-01).</summary>
public sealed record SyncScheduleDto(SyncKind Kind, bool Enabled, int IntervalMinutes, DateTimeOffset? NextRunAt, SyncRunDto? LastRun);

/// <summary>
/// SYNC-ONLINE-01: when each kind of sync runs on its own. Runs are aligned to fixed slots of the interval (UTC), so every
/// replica computes the same slot; the slot's key is unique in <c>sync_runs</c>, so only one replica runs it.
/// </summary>
public static class SyncSchedule
{
    public static TimeSpan Interval(OnlineSyncOptions o, SyncKind kind) => kind switch
    {
        SyncKind.Subscriptions => TimeSpan.FromMinutes(o.SubscriptionIntervalMinutes),
        SyncKind.Customers => TimeSpan.FromHours(o.CustomersIntervalHours),
        SyncKind.Products => TimeSpan.FromHours(o.ProductsIntervalHours),
        SyncKind.Catalog => TimeSpan.FromHours(o.CatalogIntervalHours),
        _ => TimeSpan.Zero,
    };

    public static long Slot(DateTimeOffset now, TimeSpan interval) => now.ToUnixTimeMilliseconds() / (long)interval.TotalMilliseconds;

    public static string Key(SyncKind kind, long slot) => $"{kind}@{slot}";

    public static DateTimeOffset SlotStart(long slot, TimeSpan interval) => DateTimeOffset.FromUnixTimeMilliseconds(slot * (long)interval.TotalMilliseconds);

    /// <summary>When the next scheduled run of <paramref name="kind"/> is due: now when this slot has not run yet, otherwise the next slot.</summary>
    public static async Task<DateTimeOffset?> NextRunAsync(AppDbContext db, OnlineSyncOptions o, SyncKind kind, DateTimeOffset now, CancellationToken ct)
    {
        var interval = Interval(o, kind);
        if (interval <= TimeSpan.Zero)
        {
            return null;
        }
        var slot = Slot(now, interval);
        var key = Key(kind, slot);
        return await db.SyncRuns.AsNoTracking().AnyAsync(r => r.ScheduleKey == key, ct) ? SlotStart(slot + 1, interval) : now;
    }
}

/// <summary>
/// SYNC-ONLINE-01: the periodic incremental sync. Every <see cref="OnlineSyncOptions.SchedulerTick"/> it starts the
/// subscription sync of the customers with portal activity (every 15 minutes by default) and the customer and catalog
/// syncs (daily by default), each as a <see cref="SyncTrigger.Scheduled"/> run the console shows. Safe with several
/// replicas: a run is claimed by inserting it with its slot key (unique) while no other run of that kind is active (unique
/// partial index), so two runs of the same kind never overlap, whoever started them. Read-only.
/// </summary>
public sealed class OnlineSyncScheduler(
    IServiceScopeFactory scopes,
    SyncRunner runner,
    IOptions<PartnerCenterOptions> options,
    Operations.AppInstance instance,
    TimeProvider clock,
    ILogger<OnlineSyncScheduler> logger) : BackgroundService
{
    // CATALOG-SYNC-01: the catalog runs after the products mirror in the same tick.
    private static readonly SyncKind[] Kinds = [SyncKind.Subscriptions, SyncKind.Customers, SyncKind.Products, SyncKind.Catalog];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var o = options.Value.OnlineSync;
        if (!options.Value.Enabled || Kinds.All(k => SyncSchedule.Interval(o, k) <= TimeSpan.Zero))
        {
            return;
        }
        using var timer = new PeriodicTimer(o.SchedulerTick > TimeSpan.Zero ? o.SchedulerTick : TimeSpan.FromMinutes(1), clock);
        do
        {
            foreach (var kind in Kinds)
            {
                try
                {
                    if (await TryStartAsync(kind, stoppingToken) is { } runId)
                    {
                        await runner.ExecuteAsync(runId, stoppingToken);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "Scheduled {Kind} sync failed to start", kind);
                }
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Claims this slot's run of <paramref name="kind"/>; null when it is not due or another run holds it.</summary>
    public async Task<Guid?> TryStartAsync(SyncKind kind, CancellationToken ct)
    {
        var interval = SyncSchedule.Interval(options.Value.OnlineSync, kind);
        if (interval <= TimeSpan.Zero || !options.Value.Enabled)
        {
            return null;
        }
        using var scope = scopes.CreateScope();
        var dbOptions = scope.ServiceProvider.GetRequiredService<DbContextOptions<AppDbContext>>();
        await using var db = new AppDbContext(dbOptions, new SystemActor($"scheduled-{kind}"), clock);
        var key = SyncSchedule.Key(kind, SyncSchedule.Slot(clock.GetUtcNow(), interval));
        if (await db.SyncRuns.AnyAsync(r => r.ScheduleKey == key, ct) ||
            await db.SyncRuns.AnyAsync(r => r.Kind == kind && r.Scope == SyncRun.AllScope && (r.Status == SyncStatus.Pending || r.Status == SyncStatus.Running), ct))
        {
            return null;
        }
        var run = new SyncRun
        {
            Kind = kind,
            Status = SyncStatus.Pending,
            Trigger = SyncTrigger.Scheduled,
            ScheduleKey = key,
            OwnerInstanceId = instance.Id,
        };
        db.SyncRuns.Add(run);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Another replica took this slot, or a manual run of this kind started meanwhile: nothing to do.
            return null;
        }
        return run.Id;
    }
}

/// <summary>
/// SYNC-ONLINE-01: confirms writes whose result Partner Center has not shown yet (a 202, or a read right after the write
/// that still showed the old value) by reading each affected subscription with backoff (30 s, 1, 2, 5, 10, 15 min… up to
/// <see cref="OnlineSyncOptions.PendingMaxAge"/>), and settles the operation (a 202 becomes Succeeded) when it does. It
/// also keeps the SUBS-NEW-01 check of purchases Microsoft has not listed yet, every PendingSubscriptionCheckInterval.
/// Each due operation is claimed with a conditional update, so replicas never read the same one at once. Read-only.
/// </summary>
public sealed class PendingChangesReconciler(
    IServiceScopeFactory scopes,
    IOptions<PartnerCenterOptions> options,
    TimeProvider clock,
    ILogger<PendingChangesReconciler> logger)
{
    /// <summary>How long a claimed check is held before another replica may retry it (a crashed reader).</summary>
    public static readonly TimeSpan ClaimFor = TimeSpan.FromMinutes(2);

    /// <summary>Checks every due operation once; returns how many were confirmed.</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var dbOptions = scope.ServiceProvider.GetRequiredService<DbContextOptions<AppDbContext>>();
        await using var db = new AppDbContext(dbOptions, new SystemActor("pending-reconciler"), clock);
        var nowMs = clock.GetUtcNow().ToUnixTimeMilliseconds();
        var due = await db.ProvisioningOperations.AsNoTracking()
            .Where(p => p.SourceCheckDueAtMs != null && p.SourceCheckDueAtMs <= nowMs && p.Mode == ProvisioningMode.Live)
            .OrderBy(p => p.SourceCheckDueAtMs).Select(p => new { p.Id, p.SourceCheckDueAtMs }).Take(100).ToListAsync(ct);
        var confirmed = 0;
        foreach (var item in due)
        {
            var claimedUntil = clock.GetUtcNow().Add(ClaimFor).ToUnixTimeMilliseconds();
            var claimed = await db.ProvisioningOperations
                .Where(p => p.Id == item.Id && p.SourceCheckDueAtMs == item.SourceCheckDueAtMs)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.SourceCheckDueAtMs, claimedUntil), ct);
            if (claimed == 0)
            {
                continue;
            }
            try
            {
                if (await CheckAsync(scope.ServiceProvider, db, item.Id, ct))
                {
                    confirmed++;
                }
            }
            catch (DbUpdateException ex)
            {
                // CHANGELOG-APPLIED-01: another confirmer (a sync, another replica) settled the operation at the same time; its
                // "Aplicado" row stands. The claim expires and the next pass finds it confirmed.
                logger.LogInformation("Provisioning operation {OperationId} was settled by another process meanwhile ({Error})", item.Id, ex.GetType().Name);
                db.ChangeTracker.Clear();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The claim expires and the check is retried; nothing was written to Partner Center.
                logger.LogWarning(ex, "Confirming provisioning operation {OperationId} failed; retrying later", item.Id);
                db.ChangeTracker.Clear();
            }
        }
        return confirmed;
    }

    private async Task<bool> CheckAsync(IServiceProvider services, AppDbContext db, Guid operationId, CancellationToken ct)
    {
        var o = options.Value.OnlineSync;
        var sync = services.GetRequiredService<PartnerCenterSyncService>();
        var correlationId = $"confirm-{operationId}";
        const ChangeSource confirmer = ChangeSource.PendingReconciler;
        var snapshot = await db.ProvisioningOperations.AsNoTracking().SingleAsync(p => p.Id == operationId, ct);
        var tenant = await db.Organizations.AsNoTracking().Where(x => x.Id == snapshot.OrganizationId).Select(x => x.PartnerCenterTenantId).FirstOrDefaultAsync(ct);
        if (snapshot.Kind == OrderLineKind.NewSubscription && tenant is { } t &&
            await db.CustomerSubscriptions.AsNoTracking().AnyAsync(s => s.SourceOrderLineId == snapshot.OrderLineId && s.PartnerCenterSubscriptionId.StartsWith(CustomerSubscription.PlaceholderIdPrefix), ct))
        {
            // No subscription ID yet: only the customer's list can match it (by Partner Center order). It saves on its own.
            await sync.SyncSubscriptionsAsync(db, correlationId, SubscriptionSyncTarget.Organization(snapshot.OrganizationId, confirmer), ct);
            db.ChangeTracker.Clear();
        }

        var op = await db.ProvisioningOperations.SingleAsync(p => p.Id == operationId, ct);
        var line = await db.OrderLines.SingleAsync(l => l.Id == op.OrderLineId, ct);
        var now = clock.GetUtcNow();
        if (op.SourceConfirmedAt is not null)
        {
            // CHANGELOG-APPLIED-01: already confirmed by another process (a sync, the customer's "Actualizar"): nothing to read.
            op.SourceCheckDueAtMs = null;
            await db.SaveChangesAsync(ct);
            return false;
        }
        CustomerSubscription? sub;
        var reflected = false;
        if (op.Kind == OrderLineKind.NewSubscription)
        {
            sub = await db.CustomerSubscriptions.FirstOrDefaultAsync(s => s.SourceOrderLineId == op.OrderLineId, ct);
            if (sub is not null && tenant is { } tenantId && sub.PendingSourceSince is not null && !sub.HasPlaceholderId)
            {
                await sync.RefreshSubscriptionAsync(db, sub, tenantId, correlationId, ct);
            }
            reflected = sub is not null && sub.PendingSourceSince is null && !sub.HasPlaceholderId;
        }
        else
        {
            sub = await db.CustomerSubscriptions.FirstOrDefaultAsync(s => s.Id == line.TargetSubscriptionId, ct);
            if (sub is not null && tenant is { } tenantId)
            {
                reflected = await sync.RefreshSubscriptionAsync(db, sub, tenantId, correlationId, ct) && ProvisioningService.Reflects(op, line, sub);
            }
        }

        if (reflected)
        {
            // CHANGELOG-APPLIED-01: settles the operation and adds its single "Aplicado" row (before: the "Enviado" row's quantity).
            await ChangeLog.ConfirmAppliedAsync(db, op, line, sub, confirmer, now, ct);
            logger.LogInformation("Partner Center reflects provisioning operation {OperationId} after {Checks} checks", op.Id, op.SourceChecks + 1);
        }
        else
        {
            op.SourceChecks++;
            var age = now - (op.CompletedAt ?? op.CreatedAt);
            if (tenant is null || age >= o.PendingMaxAge)
            {
                // Left to the periodic sync (and, for purchases, to the slower pending check): the card keeps "Aplicando". The
                // log says so once ("No confirmado"); a later confirmation by a sync still adds "Aplicado".
                op.SourceCheckDueAtMs = null;
                await ChangeLog.AddNotConfirmedAsync(db, op, line, sub, confirmer, now, o.PendingMaxAge, ct);
                logger.LogWarning("Partner Center did not reflect provisioning operation {OperationId} within {MaxAge}; the periodic sync keeps checking",
                    op.Id, o.PendingMaxAge);
            }
            else
            {
                op.SourceCheckDueAtMs = now.Add(o.BackoffFor(op.SourceChecks)).ToUnixTimeMilliseconds();
            }
        }
        await db.SaveChangesAsync(ct);
        return reflected;
    }

    /// <summary>SUBS-NEW-01's long tail: purchases still unlisted after the fast backoff, read by ID.</summary>
    public async Task<int> ConfirmPurchasesAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var dbOptions = scope.ServiceProvider.GetRequiredService<DbContextOptions<AppDbContext>>();
        await using var db = new AppDbContext(dbOptions, new SystemActor("pending-subscriptions"), clock);
        var client = scope.ServiceProvider.GetRequiredService<IPartnerCenterClient>();
        return await PurchasedSubscriptions.ConfirmPendingAsync(db, client, clock.GetUtcNow(), logger, ct);
    }
}

/// <summary>Runs <see cref="PendingChangesReconciler"/> every PendingPollInterval and the purchase check every PendingSubscriptionCheckInterval.</summary>
public sealed class PendingChangesWorker(
    PendingChangesReconciler reconciler,
    IOptions<PartnerCenterOptions> options,
    TimeProvider clock,
    ILogger<PendingChangesWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var o = options.Value;
        if (!o.Enabled || !o.OnlineSync.PendingReconcilerEnabled)
        {
            return;
        }
        var poll = o.OnlineSync.PendingPollInterval > TimeSpan.Zero ? o.OnlineSync.PendingPollInterval : TimeSpan.FromSeconds(30);
        var nextPurchaseCheck = clock.GetUtcNow() + o.PendingSubscriptionCheckInterval;
        using var timer = new PeriodicTimer(poll, clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await reconciler.RunOnceAsync(stoppingToken);
                if (clock.GetUtcNow() >= nextPurchaseCheck)
                {
                    nextPurchaseCheck = clock.GetUtcNow() + o.PendingSubscriptionCheckInterval;
                    await reconciler.ConfirmPurchasesAsync(stoppingToken);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Confirming pending Partner Center changes failed; retrying on the next pass");
            }
        }
    }
}
