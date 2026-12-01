using CspCommerce.Api.Domain;
using CspCommerce.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Notifications;

/// <summary>Where a license action email stands (NOTIFY-EMAIL-01). Stored as text.</summary>
public enum LicenseNotificationStatus
{
    /// <summary>Waiting to be sent, or retrying after a failed attempt (<see cref="LicenseActionNotification.LastError"/>).</summary>
    Pending,

    /// <summary>Accepted by the email service for every recipient.</summary>
    Sent,

    /// <summary>Gave up after <see cref="OutboxWorkerOptions.MaxAttempts"/> attempts; the provisioning is not affected.</summary>
    Failed,

    /// <summary>Deliberately not sent; <see cref="LicenseActionNotification.ReasonCode"/> says why.</summary>
    Skipped,
}

/// <summary>Stable reasons of a skipped or failed license action email (the console explains each one).</summary>
public static class LicenseNotificationReasons
{
    /// <summary><c>Notifications:Email:Enabled</c> is false.</summary>
    public const string EmailDisabled = "email-disabled";

    /// <summary>The organization has no Global Administrator with a known email (none has signed in to the portal yet).</summary>
    public const string NoGlobalAdmins = "no-global-admins";

    /// <summary><c>Notifications:Email:RecipientAllowlist</c> left every Global Administrator out.</summary>
    public const string NotAllowlisted = "recipients-not-allowlisted";

    /// <summary>The email service did not accept the message after every retry.</summary>
    public const string SendFailed = "send-failed";
}

/// <summary>
/// NOTIFY-EMAIL-01: one email per license action that Partner Center applied (purchase, increase, decrease, cancellation),
/// for the customer's Global Administrators. Written in the same save as the change log's single "Aplicado" row of its
/// provisioning operation, whatever the origin (self-service direct execution, partner approval, automatic provisioning),
/// and unique per operation, so an action is notified once even when several processes confirm it. The row is a snapshot:
/// the email never depends on data that may change later. Delivery (<see cref="LicenseActionNotificationDispatcher"/>)
/// retries with backoff and never touches the provisioning.
/// </summary>
public class LicenseActionNotification
{
    public const int TextMaxLength = 256;
    public const int ErrorMaxLength = 500;

    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }

    /// <summary>The provisioning operation whose "Aplicado" row raised it. Unique: one email per action.</summary>
    public Guid ProvisioningOperationId { get; set; }

    public Guid OrderId { get; set; }
    public string? OrderNumber { get; set; }
    public ChangeAction Action { get; set; }
    public ProvisioningTrigger Trigger { get; set; }
    public string? ProductName { get; set; }
    public int? QuantityBefore { get; set; }
    public int? QuantityAfter { get; set; }

    /// <summary>Who asked for the change (the order's "Solicitado" row); in the email a customer by name, partner staff as the partner.</summary>
    public string? ActorName { get; set; }

    public string? ActorUpn { get; set; }
    public ChangeActorRole ActorRole { get; set; }

    /// <summary>When Microsoft showed the change applied (the "Aplicado" row); Unix ms in <see cref="OccurredAtMs"/>.</summary>
    public DateTimeOffset OccurredAt { get; set; }

    public long OccurredAtMs { get; set; }

    public LicenseNotificationStatus Status { get; set; } = LicenseNotificationStatus.Pending;
    public string? ReasonCode { get; set; }
    public int RecipientCount { get; set; }
    public int Attempts { get; set; }
    public long NextAttemptAtMs { get; set; }
    public long? LockedUntilMs { get; set; }
    public DateTimeOffset? ProcessedAt { get; set; }

    /// <summary>Last delivery error: status and error code only, never addresses or bodies.</summary>
    public string? LastError { get; set; }

    public static bool IsLicenseAction(ChangeAction action) =>
        action is ChangeAction.Purchase or ChangeAction.Increase or ChangeAction.Decrease or ChangeAction.Cancellation;

    /// <summary>
    /// Adds the notification of the operation's "Aplicado" row to the caller's unit of work (the caller saves both together).
    /// Nothing for dry runs, for the partner's own services (nothing was sent to Microsoft) or when the operation already has
    /// one. Never throws for a notification: the change log and the provisioning come first.
    /// </summary>
    public static async Task AddForAppliedAsync(
        AppDbContext db, ProvisioningOperation op, OrderLine line, SubscriptionChangeLogEntry applied, SubscriptionChangeLogEntry? sent,
        CancellationToken ct)
    {
        if (op.Mode != ProvisioningMode.Live || !IsLicenseAction(applied.Action))
        {
            return;
        }
        if (await db.CatalogItems.IgnoreQueryFilters().AsNoTracking().AnyAsync(i => i.Id == line.CatalogItemId && i.Kind == CatalogItemKind.ManagedService, ct))
        {
            return;
        }
        if (db.LicenseActionNotifications.Local.Any(n => n.ProvisioningOperationId == op.Id) ||
            await db.LicenseActionNotifications.AsNoTracking().AnyAsync(n => n.ProvisioningOperationId == op.Id, ct))
        {
            return;
        }
        var cancellation = applied.Action == ChangeAction.Cancellation;
        // Who asked for it: the order's "Solicitado" row (the customer, or the partner's staff from the console). The write's
        // own row carries whoever started the provisioning, which after a partner approval is the approver.
        var requested = db.SubscriptionChangeLog.Local.FirstOrDefault(e => e.OrderId == op.OrderId && e.Result == ChangeResult.Requested)
            ?? await db.SubscriptionChangeLog.AsNoTracking().Where(e => e.OrderId == op.OrderId && e.Result == ChangeResult.Requested)
                .OrderBy(e => e.OccurredAtMs).FirstOrDefaultAsync(ct)
            ?? sent;
        db.LicenseActionNotifications.Add(new LicenseActionNotification
        {
            OrganizationId = op.OrganizationId,
            ProvisioningOperationId = op.Id,
            OrderId = op.OrderId,
            OrderNumber = applied.OrderNumber,
            Action = applied.Action,
            Trigger = op.Trigger,
            ProductName = Clip(applied.ProductName ?? line.ItemName, TextMaxLength),
            QuantityBefore = applied.QuantityBefore,
            // A cancelled subscription keeps its last quantity in Microsoft; for the customer it now has no licenses.
            QuantityAfter = cancellation ? 0 : applied.QuantityAfter,
            ActorName = Clip(requested?.ActorName, 200),
            ActorUpn = Clip(requested?.ActorUpn, TextMaxLength),
            ActorRole = requested?.ActorRole ?? op.Trigger switch
            {
                ProvisioningTrigger.SelfService => ChangeActorRole.Customer,
                ProvisioningTrigger.Manual => ChangeActorRole.Admin,
                _ => ChangeActorRole.System,
            },
            OccurredAt = applied.OccurredAt,
            OccurredAtMs = applied.OccurredAtMs,
            // Due at once (the "Aplicado" row may be stamped a few ms ahead so it sorts after its "Enviado").
            NextAttemptAtMs = 0,
        });
    }

    internal static string? Clip(string? value, int max) => value is { Length: var l } && l > max ? value[..max] : value;
}
