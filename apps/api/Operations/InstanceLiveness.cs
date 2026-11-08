using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Operations;

/// <summary>Identity of this API process. Background jobs record it as their owner when they are queued.</summary>
public sealed class AppInstance
{
    public Guid Id { get; } = Guid.NewGuid();
}

/// <summary>Liveness record of one API process; jobs owned by an instance without a recent heartbeat are orphaned.</summary>
public class WorkerInstance
{
    public Guid Id { get; set; }
    public string? MachineName { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset HeartbeatAt { get; set; }
}

/// <summary>
/// Keeps this instance's heartbeat fresh and periodically recovers work orphaned by instances that stopped (crash,
/// restart, scale-in). Work owned by a live instance, including other replicas, is never touched (Codex review H01).
/// </summary>
public sealed class InstanceHeartbeatService(
    IServiceScopeFactory scopes, AppInstance instance, TimeProvider clock, ILogger<InstanceHeartbeatService> logger) : BackgroundService
{
    public static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(30);

    /// <summary>An instance silent for this long is considered gone.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var tick = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<AppDbContext>>();
                await using var db = new AppDbContext(options, new SystemActor("instance-heartbeat"), clock);
                await BeatAsync(db, instance.Id, clock, stoppingToken);
                // Recover on start and then every other beat (about once a minute).
                if (tick++ % 2 == 0)
                {
                    var staleAfter = scope.ServiceProvider.GetService<Microsoft.Extensions.Options.IOptions<Billing.BillingOptions>>()?.Value.StaleIngestAfter;
                    var result = await StartupRecovery.RecoverAsync(db, clock, stoppingToken, instance.Id, staleAfter);
                    if (result != new RecoveryResult(0, 0, 0, 0))
                    {
                        logger.LogWarning("Recovered work orphaned by stopped instances: {Result}", result);
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Liveness must never stop the API; a missed beat is retried on the next tick.
                logger.LogError(ex, "Instance heartbeat or recovery failed");
            }
            await Task.Delay(HeartbeatInterval, clock, stoppingToken);
        }
    }

    public static async Task BeatAsync(AppDbContext db, Guid instanceId, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var all = await db.WorkerInstances.ToListAsync(ct);
        var row = all.FirstOrDefault(i => i.Id == instanceId);
        if (row is null)
        {
            db.WorkerInstances.Add(new WorkerInstance { Id = instanceId, MachineName = Environment.MachineName, StartedAt = now, HeartbeatAt = now });
        }
        else
        {
            row.HeartbeatAt = now;
        }
        // Forget instances that have been gone for a day (one row per process: filtered in memory).
        db.WorkerInstances.RemoveRange(all.Where(i => i.HeartbeatAt < now.AddDays(-1)));
        await db.SaveChangesAsync(ct);
    }
}
