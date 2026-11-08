using CspCommerce.Api.Domain;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using CspCommerce.Api.Billing;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Operations;

public sealed record RecoveryResult(int SyncRuns, int PurchasesToRetry, int ChangesToReconcile, int Invoices, int ImportRuns = 0);

/// <summary>
/// Background work runs on in-process queues, so a stopped instance loses whatever it had queued or running. Work whose
/// owner instance has no recent heartbeat (or has no owner) is closed out explicitly so it neither blocks new runs nor
/// stays "running" forever; work owned by a live instance, including other replicas, is left alone:
/// <list type="bullet">
/// <item>sync runs and invoice ingestions are marked failed (both are safe to start again);</item>
/// <item>interrupted purchases are marked failed: a retry checks out the same cart, so it cannot buy twice;</item>
/// <item>interrupted subscription PATCHes become NeedsReconciliation: their outcome is unknown and must be checked.</item>
/// </list>
/// </summary>
public static class StartupRecovery
{
    public const string Reason = "Interrupted by an application restart.";

    /// <summary>Shown on an invoice whose ingestion was lost with its instance.</summary>
    public const string InvoiceReason = "Ingesta interrumpida, reintenta: la API se reinició durante la ingesta.";

    /// <param name="staleIngestAfter">
    /// Also release invoices "Ingesting" without progress for this long, whoever owns them (a live instance whose worker
    /// lost the work, e.g. an exception that escaped an older version). Null keeps owner-based recovery only.
    /// </param>
    public static async Task<RecoveryResult> RecoverAsync(AppDbContext db, TimeProvider clock, CancellationToken ct, Guid? currentInstance = null,
        TimeSpan? staleIngestAfter = null)
    {
        var now = clock.GetUtcNow();
        // Work owned by an instance with a recent heartbeat (this one included) is still being processed somewhere.
        var staleBefore = now - InstanceHeartbeatService.StaleAfter;
        // One row per API process: small enough to filter in memory (and portable across providers).
        var live = (await db.WorkerInstances.AsNoTracking().ToListAsync(ct)).Where(i => i.HeartbeatAt >= staleBefore).Select(i => i.Id).ToList();
        if (currentInstance is { } self)
        {
            live.Add(self);
        }
        bool Orphaned(Guid? owner) => owner is null || !live.Contains(owner.Value);

        var runs = (await db.SyncRuns.Where(r => r.Status == SyncStatus.Pending || r.Status == SyncStatus.Running).ToListAsync(ct))
            .Where(r => Orphaned(r.OwnerInstanceId)).ToList();
        foreach (var run in runs)
        {
            run.Status = SyncStatus.Failed;
            run.Error = Reason;
            run.CompletedAt = now;
        }

        var ops = (await db.ProvisioningOperations
            .Where(p => p.Mode == ProvisioningMode.Live && (p.Status == ProvisioningStatus.Pending || p.Status == ProvisioningStatus.InProgress))
            .ToListAsync(ct)).Where(p => Orphaned(p.OwnerInstanceId)).ToList();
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
        foreach (var dry in (await db.ProvisioningOperations
                     .Where(p => p.Mode == ProvisioningMode.DryRun && (p.Status == ProvisioningStatus.Pending || p.Status == ProvisioningStatus.InProgress))
                     .ToListAsync(ct)).Where(p => Orphaned(p.OwnerInstanceId)))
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

        var invoices = (await db.PartnerInvoices.Where(i => i.IngestStatus == InvoiceIngestStatus.Ingesting).ToListAsync(ct))
            .Where(i => Orphaned(i.OwnerInstanceId) || (staleIngestAfter is { } after && StaleIngestion.IsStale(i, now, after))).ToList();
        foreach (var invoice in invoices)
        {
            StaleIngestion.Release(invoice, now, Orphaned(invoice.OwnerInstanceId) ? InvoiceReason : StaleIngestion.StaleReason(staleIngestAfter!.Value));
        }

        var importRuns = (await db.BillingImportRuns.Where(r => r.Status == BillingImportStatus.Running).ToListAsync(ct))
            .Where(r => Orphaned(r.OwnerInstanceId)).ToList();
        foreach (var importRun in importRuns)
        {
            importRun.Status = BillingImportStatus.Failed;
            importRun.Error = Reason;
            importRun.CompletedAt = now;
        }

        await db.SaveChangesAsync(ct);
        return new RecoveryResult(runs.Count, purchases, changes, invoices.Count, importRuns.Count);
    }
}
