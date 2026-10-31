using System.Threading.Channels;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.PartnerCenter;

/// <summary>
/// In-process queue of sync run IDs. Runs are persisted first, so the queue only carries work notifications.
/// To be replaced by Azure Service Bus when workers are split from the API (ADR 0001).
/// </summary>
public sealed class SyncQueue
{
    private readonly Channel<Guid> _channel = Channel.CreateUnbounded<Guid>(new UnboundedChannelOptions { SingleReader = true });

    public ValueTask EnqueueAsync(Guid runId, CancellationToken ct) => _channel.Writer.WriteAsync(runId, ct);

    public IAsyncEnumerable<Guid> ReadAllAsync(CancellationToken ct) => _channel.Reader.ReadAllAsync(ct);
}

public sealed class SyncWorker(
    SyncQueue queue,
    IServiceScopeFactory scopes,
    TimeProvider clock,
    Security.CustomerTenantDirectoryRefresher tenantDirectory,
    ILogger<SyncWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var runId in queue.ReadAllAsync(stoppingToken))
        {
            try
            {
                await ProcessAsync(runId, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Sync run {RunId} crashed", runId);
            }
        }
    }

    /// <summary>New customer tenants can sign in as soon as their sync finishes.</summary>
    private async Task<SyncCounts> SyncCustomersAndRefreshDirectoryAsync(PartnerCenterSyncService sync, AppDbContext db, string correlationId, CancellationToken ct)
    {
        var counts = await sync.SyncCustomersAsync(db, correlationId, ct);
        tenantDirectory.RequestRefresh();
        return counts;
    }

    private async Task ProcessAsync(Guid runId, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<AppDbContext>>();
        var sync = scope.ServiceProvider.GetRequiredService<PartnerCenterSyncService>();
        var correlationId = runId.ToString();

        // Background work runs as the system actor: it must see every tenant to mirror Partner Center.
        await using var db = new AppDbContext(options, new SystemActor(correlationId), clock);
        var run = await db.SyncRuns.FirstOrDefaultAsync(r => r.Id == runId, ct);
        if (run is null || run.Status != SyncStatus.Pending)
        {
            return;
        }

        run.Status = SyncStatus.Running;
        run.StartedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);

        using (logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = correlationId, ["SyncKind"] = run.Kind }))
        {
            SyncCounts? counts = null;
            string? error = null;
            try
            {
                counts = run.Kind switch
                {
                    SyncKind.Customers => await SyncCustomersAndRefreshDirectoryAsync(sync, db, correlationId, ct),
                    SyncKind.Subscriptions => await sync.SyncSubscriptionsAsync(db, correlationId, ct),
                    SyncKind.Products => await sync.SyncProductsAsync(db, correlationId, ct),
                    _ => throw new InvalidOperationException($"Unknown sync kind {run.Kind}"),
                };
            }
            catch (PartnerCenterException ex)
            {
                error = $"HTTP {ex.StatusCode}{(ex.ErrorCode is { } c ? $" code {c}" : "")} (request {ex.RequestId})";
                logger.LogError("Sync {Kind} failed: {Error}", run.Kind, error);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                error = ex.GetType().Name;
                logger.LogError(ex, "Sync {Kind} failed", run.Kind);
            }

            db.ChangeTracker.Clear();
            run = await db.SyncRuns.SingleAsync(r => r.Id == runId, ct);
            run.CompletedAt = clock.GetUtcNow();
            if (counts is not null)
            {
                run.ItemsRead = counts.Read;
                run.ItemsCreated = counts.Created;
                run.ItemsUpdated = counts.Updated;
                run.ItemsFailed = counts.Failed;
                run.Error = counts.Error;
                run.Status = counts.Failed > 0 ? SyncStatus.CompletedWithErrors : SyncStatus.Succeeded;
            }
            else
            {
                run.Status = SyncStatus.Failed;
                run.Error = error;
            }
            await db.SaveChangesAsync(ct);
            logger.LogInformation("Sync {Kind} finished with {Status}", run.Kind, run.Status);
        }
    }
}
