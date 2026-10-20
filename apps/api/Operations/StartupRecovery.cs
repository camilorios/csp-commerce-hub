using CspCommerce.Api.Domain;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Operations;

public sealed record RecoveryResult(int SyncRuns, int PurchasesToRetry, int ChangesToReconcile, int Invoices);

/// <summary>
/// Background work runs on in-process queues, so a restart loses whatever was queued or running. On startup, work
/// that can no longer finish is closed out explicitly so it neither blocks new runs nor stays "running" forever:
/// <list type="bullet">
/// <item>sync runs and invoice ingestions are marked failed (both are safe to start again);</item>
/// <item>interrupted purchases are marked failed: a retry checks out the same cart, so it cannot buy twice;</item>
/// <item>interrupted subscription PATCHes become NeedsReconciliation: their outcome is unknown and must be checked.</item>
/// </list>
/// </summary>
public static class StartupRecovery
{
    public const string Reason = "Interrupted by an application restart.";

    public static async Task<RecoveryResult> RecoverAsync(AppDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow();

        var runs = await db.SyncRuns.Where(r => r.Status == SyncStatus.Pending || r.Status == SyncStatus.Running).ToListAsync(ct);
        foreach (var run in runs)
        {
            run.Status = SyncStatus.Failed;
            run.Error = Reason;
            run.CompletedAt = now;
        }

        var ops = await db.ProvisioningOperations
            .Where(p => p.Mode == ProvisioningMode.Live && (p.Status == ProvisioningStatus.Pending || p.Status == ProvisioningStatus.InProgress))
            .ToListAsync(ct);
        int purchases = 0, changes = 0;
        foreach (var op in ops)
        {
            if (op.Kind == OrderLineKind.NewSubscription || op.Status == ProvisioningStatus.Pending)
            {
                op.Status = ProvisioningStatus.Failed;
                purchases++;
            }
            else
            {
                op.Status = ProvisioningStatus.NeedsReconciliation;
                changes++;
            }
            op.Error = Reason;
            op.CompletedAt = now;
        }
        // Dry runs never sent anything; just close them.
        foreach (var dry in await db.ProvisioningOperations
                     .Where(p => p.Mode == ProvisioningMode.DryRun && (p.Status == ProvisioningStatus.Pending || p.Status == ProvisioningStatus.InProgress))
                     .ToListAsync(ct))
        {
            dry.Status = ProvisioningStatus.Failed;
            dry.Error = Reason;
            dry.CompletedAt = now;
        }

        var orderIds = ops.Select(o => o.OrderId).Distinct().ToList();
        foreach (var order in await db.Orders.Where(o => orderIds.Contains(o.Id) && o.Status == OrderStatus.Provisioning).ToListAsync(ct))
        {
            order.CompleteProvisioning(allSucceeded: false);
        }

        var invoices = await db.PartnerInvoices.Where(i => i.IngestStatus == InvoiceIngestStatus.Ingesting).ToListAsync(ct);
        foreach (var invoice in invoices)
        {
            invoice.IngestStatus = InvoiceIngestStatus.Failed;
            invoice.Error = Reason;
        }

        await db.SaveChangesAsync(ct);
        return new RecoveryResult(runs.Count, purchases, changes, invoices.Count);
    }
}

public sealed class StartupRecoveryService(IServiceScopeFactory scopes, TimeProvider clock, ILogger<StartupRecoveryService> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<AppDbContext>>();
        await using var db = new AppDbContext(options, new SystemActor("startup-recovery"), clock);
        try
        {
            var result = await StartupRecovery.RecoverAsync(db, clock, cancellationToken);
            if (result != new RecoveryResult(0, 0, 0, 0))
            {
                logger.LogWarning("Recovered interrupted work after restart: {Result}", result);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Recovery must not stop the API from starting; the work stays visible as running.
            logger.LogError(ex, "Startup recovery failed");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
