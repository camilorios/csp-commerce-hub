using CspCommerce.Api.Domain;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Billing;

/// <summary>
/// Publishes the stage and line count of a running ingestion so the console shows real progress and the stale check
/// sees a sign of life. Best effort: a missed update never fails the ingestion. Only the attempt that owns the invoice
/// writes (a superseded attempt cannot overwrite a retry).
/// </summary>
public sealed class IngestProgress(
    AppDbContext db, Guid invoiceId, Guid attempt, TimeProvider clock, ILogger logger, DbContextOptions<AppDbContext>? sideOptions)
{
    private static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(5);
    private InvoiceIngestStage? _lastStage;
    private DateTimeOffset _lastAt;

    /// <summary>
    /// Inside the import transaction an update on the same connection would stay invisible until commit, so it goes
    /// through a second connection (PostgreSQL only: SQLite has a single writer and would block).
    /// </summary>
    public bool InTransaction { get; set; }

    public async Task ReportAsync(InvoiceIngestStage stage, int lines, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        if (stage == _lastStage && now - _lastAt < MinInterval)
        {
            return;
        }
        if (InTransaction && sideOptions is null)
        {
            return;
        }
        try
        {
            if (InTransaction)
            {
                await using var side = new AppDbContext(sideOptions!, new SystemActor(invoiceId.ToString()), clock);
                await UpdateAsync(side, stage, lines, now, ct);
            }
            else
            {
                await UpdateAsync(db, stage, lines, now, ct);
            }
            _lastStage = stage;
            _lastAt = now;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "Could not publish ingestion progress for invoice {InvoiceId}", invoiceId);
        }
    }

    private Task<int> UpdateAsync(AppDbContext context, InvoiceIngestStage stage, int lines, DateTimeOffset now, CancellationToken ct) =>
        context.PartnerInvoices
            .Where(i => i.Id == invoiceId && i.IngestAttemptId == attempt && i.IngestStatus == InvoiceIngestStatus.Ingesting)
            .ExecuteUpdateAsync(s => s
                .SetProperty(i => i.IngestStage, stage)
                .SetProperty(i => i.IngestProcessedLines, lines)
                .SetProperty(i => i.IngestProgressAt, now), ct);
}

/// <summary>
/// Releases invoices left "Ingesting" without progress (a crashed worker, a lost in-process queue, or a version that let
/// an exception escape) so Finance can retry them instead of getting a 409 forever.
/// </summary>
public static class StaleIngestion
{
    public const string Message = "Ingesta interrumpida, reintenta.";

    public static bool IsStale(PartnerInvoice invoice, DateTimeOffset now, TimeSpan after) =>
        invoice.IngestStatus == InvoiceIngestStatus.Ingesting &&
        (invoice.IngestProgressAt ?? invoice.UpdatedAt ?? invoice.CreatedAt) < now - after;

    public static void Release(PartnerInvoice invoice, DateTimeOffset now, string reason)
    {
        invoice.IngestStatus = InvoiceIngestStatus.Failed;
        invoice.Error = invoice.IngestAttemptId is { } attempt ? $"{reason} (ref. {BillingService.Ref(attempt)})" : reason;
        invoice.IngestStage = null;
        invoice.IngestProgressAt = now;
    }

    public static string StaleReason(TimeSpan after) =>
        $"{Message} No hubo progreso en {(after.TotalMinutes >= 1 ? $"{after.TotalMinutes:0} min" : $"{after.TotalSeconds:0} s")}.";

    /// <summary>Releases every stale ingestion; returns how many. Safe to call from any replica, at any time.</summary>
    public static async Task<int> ReleaseAsync(AppDbContext db, DateTimeOffset now, TimeSpan after, ILogger? logger, CancellationToken ct)
    {
        // Few rows are ever "Ingesting": filtered in memory for provider portability (SQLite cannot compare DateTimeOffset).
        var stale = (await db.PartnerInvoices.Where(i => i.IngestStatus == InvoiceIngestStatus.Ingesting).ToListAsync(ct))
            .Where(i => IsStale(i, now, after)).ToList();
        foreach (var invoice in stale)
        {
            Release(invoice, now, StaleReason(after));
            logger?.LogWarning("Released stale ingestion of invoice {Invoice} (attempt {CorrelationId}): no progress for {After}",
                invoice.InvoiceNumber, invoice.IngestAttemptId, after);
        }
        if (stale.Count > 0)
        {
            await db.SaveChangesAsync(ct);
        }
        return stale.Count;
    }
}
