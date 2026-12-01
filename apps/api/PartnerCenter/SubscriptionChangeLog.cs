using System.Security.Claims;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Provisioning;
using CspCommerce.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.PartnerCenter;

/// <summary>Who did something, as written in the change log: identity, role, origin and the request it came in.</summary>
public sealed record ChangeLogActor(
    Guid? ObjectId, string? Name, string? Upn, ChangeActorRole Role, ChangeSource Source, string? CorrelationId,
    string? IpAddress, string? UserAgent)
{
    public static ChangeLogActor System(ChangeSource source, string? correlationId, Guid? objectId = null) =>
        new(objectId, null, null, ChangeActorRole.System, source, correlationId, null, null);

    /// <summary>The signed-in caller of an HTTP request: customer, operator or admin, with IP and user agent.</summary>
    public static ChangeLogActor FromHttp(HttpContext http, ICurrentUser user, ChangeSource source)
    {
        var principal = http.User;
        var role = !user.IsPartnerStaff ? ChangeActorRole.Customer
            : principal.IsInRole(PartnerRoles.PlatformAdmin) ? ChangeActorRole.Admin
            : ChangeActorRole.Operator;
        var upn = principal.FindFirstValue("preferred_username") ?? principal.FindFirstValue(ClaimTypes.Upn)
            ?? principal.FindFirstValue("upn") ?? principal.FindFirstValue(ClaimTypes.Email) ?? principal.FindFirstValue("email");
        var name = principal.FindFirstValue("name") ?? principal.FindFirstValue(ClaimTypes.Name);
        var agent = http.Request.Headers.UserAgent.ToString();
        return new ChangeLogActor(user.ObjectId, Clip(name, 200), Clip(upn, 256), role, source, user.CorrelationId ?? http.TraceIdentifier,
            http.Connection.RemoteIpAddress?.ToString(), string.IsNullOrEmpty(agent) ? null : Clip(agent, 512));
    }

    internal static string? Clip(string? value, int max) => value is { Length: var l } && l > max ? value[..max] : value;
}

/// <summary>A portal write still waiting to be confirmed in Microsoft: its operation, its subscription and the expected result.</summary>
public sealed record PendingConfirmation(Guid OperationId, Guid SubscriptionId, OrderLineKind Kind, int Quantity)
{
    public bool IsShownBy(CustomerSubscription sub) =>
        sub.Id == SubscriptionId &&
        (Kind == OrderLineKind.Cancellation
            ? string.Equals(sub.Status, "deleted", StringComparison.OrdinalIgnoreCase)
            : sub.Quantity == Quantity);
}

/// <summary>Writes of the change log while a portal write is still being confirmed in Partner Center (SYNC-ONLINE-01).</summary>
public sealed class ExpectedResults(IReadOnlyList<PendingConfirmation> pending)
{
    public static readonly ExpectedResults None = new([]);

    /// <summary>The writes waiting for confirmation, oldest first.</summary>
    public IReadOnlyList<PendingConfirmation> Pending => pending;

    /// <summary>Whether the subscription now shows the result of a write the portal sent itself.</summary>
    public bool Matches(CustomerSubscription sub) => pending.Any(p => p.IsShownBy(sub));
}

/// <summary>
/// SYNC-ONLINE-01: the append-only change log of customers' subscriptions (<see cref="SubscriptionChangeLogEntry"/>).
/// Entries are added to the caller's context and saved with the change they describe, never updated or deleted.
/// </summary>
public static class ChangeLog
{
    public static ChangeAction ActionOf(OrderLine line) => line.Kind switch
    {
        OrderLineKind.NewSubscription => ChangeAction.Purchase,
        OrderLineKind.Cancellation => ChangeAction.Cancellation,
        _ => line.Quantity >= (line.PreviousQuantity ?? 0) ? ChangeAction.Increase : ChangeAction.Decrease,
    };

    public static ChangeSource SourceOf(ProvisioningTrigger trigger) => trigger switch
    {
        ProvisioningTrigger.SelfService => ChangeSource.SelfServicePortal,
        ProvisioningTrigger.AutoOnApproval => ChangeSource.AutoProvisioning,
        _ => ChangeSource.AdminConsole,
    };

    /// <summary>One "requested" entry per line of an order the customer just submitted (or a partner just acted on).</summary>
    public static async Task AddRequestedAsync(
        AppDbContext db, ChangeLogActor actor, Order order, DateTimeOffset now, CancellationToken ct, ChangeResult result = ChangeResult.Requested,
        string? code = null)
    {
        var org = await db.Organizations.AsNoTracking().Where(o => o.Id == order.OrganizationId)
            .Select(o => new { o.Name, o.PartnerCenterTenantId }).FirstOrDefaultAsync(ct);
        var targets = order.Lines.Where(l => l.TargetSubscriptionId != null).Select(l => l.TargetSubscriptionId!.Value).ToList();
        var subs = targets.Count == 0 ? []
            : await db.CustomerSubscriptions.AsNoTracking().Where(s => targets.Contains(s.Id)).ToDictionaryAsync(s => s.Id, ct);
        foreach (var line in order.Lines.Where(l => !l.IsDeleted))
        {
            var sub = line.TargetSubscriptionId is { } t ? subs.GetValueOrDefault(t) : null;
            int? before = line.Kind == OrderLineKind.NewSubscription ? 0 : line.PreviousQuantity ?? sub?.Quantity;
            db.SubscriptionChangeLog.Add(new SubscriptionChangeLogEntry
            {
                OccurredAt = now,
                OccurredAtMs = now.ToUnixTimeMilliseconds(),
                OrganizationId = order.OrganizationId,
                OrganizationName = org?.Name,
                CustomerTenantId = org?.PartnerCenterTenantId,
                ActorObjectId = actor.ObjectId,
                ActorName = actor.Name,
                ActorUpn = actor.Upn,
                ActorRole = actor.Role,
                Source = actor.Source,
                Action = ActionOf(line),
                SubscriptionId = sub?.Id,
                PartnerCenterSubscriptionId = sub?.PartnerCenterSubscriptionId,
                ProductName = ChangeLogActor.Clip(sub?.FriendlyName ?? sub?.OfferName ?? line.ItemName, 256),
                QuantityBefore = before,
                QuantityAfter = RequestedQuantity(line),
                StatusBefore = sub?.Status,
                StatusAfter = RequestedStatus(line, sub?.Status),
                Result = result,
                ResultCode = code,
                Detail = RequestedDetail(line, before),
                OrderId = order.Id,
                OrderNumber = order.Number,
                CorrelationId = ChangeLogActor.Clip(actor.CorrelationId, 64),
                IpAddress = ChangeLogActor.Clip(actor.IpAddress, 64),
                UserAgent = actor.UserAgent,
            });
        }
    }

    /// <summary>Detail written with a rejected request (QTY-REJECT-01).</summary>
    public const string RejectedDetail = "Rechazado — sin cambios en la suscripción";

    /// <summary>Detail written with a withdrawn request (QTY-REJECT-01).</summary>
    public const string WithdrawnDetail = "Retirado por el cliente — sin cambios en la suscripción";

    /// <summary>
    /// QTY-REJECT-01: entries for an order closed without being applied (rejected or withdrawn). Nothing was sent to Partner
    /// Center, so each entry records the subscription as it still is: the same quantity and status before and after. The
    /// entries are built before the transition and added by the caller in the same save as the order's new status.
    /// </summary>
    public static async Task<List<SubscriptionChangeLogEntry>> ClosedWithoutChangeAsync(
        AppDbContext db, ChangeLogActor actor, Order order, ChangeResult result, DateTimeOffset now, CancellationToken ct)
    {
        var org = await db.Organizations.AsNoTracking().Where(o => o.Id == order.OrganizationId)
            .Select(o => new { o.Name, o.PartnerCenterTenantId }).FirstOrDefaultAsync(ct);
        var targets = order.Lines.Where(l => l.TargetSubscriptionId != null).Select(l => l.TargetSubscriptionId!.Value).ToList();
        var subs = targets.Count == 0 ? []
            : await db.CustomerSubscriptions.AsNoTracking().Where(s => targets.Contains(s.Id)).ToDictionaryAsync(s => s.Id, ct);
        var code = result == ChangeResult.Rejected ? OrderRejectedCode : OrderWithdrawnCode;
        var detail = result == ChangeResult.Rejected ? RejectedDetail : WithdrawnDetail;
        var entries = new List<SubscriptionChangeLogEntry>();
        foreach (var line in order.Lines.Where(l => !l.IsDeleted))
        {
            var sub = line.TargetSubscriptionId is { } t ? subs.GetValueOrDefault(t) : null;
            // A purchase that was never made has no licenses; a change keeps the subscription's current quantity.
            int? quantity = line.Kind == OrderLineKind.NewSubscription ? 0 : sub?.Quantity ?? line.PreviousQuantity;
            entries.Add(new SubscriptionChangeLogEntry
            {
                OccurredAt = now,
                OccurredAtMs = now.ToUnixTimeMilliseconds(),
                OrganizationId = order.OrganizationId,
                OrganizationName = org?.Name,
                CustomerTenantId = org?.PartnerCenterTenantId,
                ActorObjectId = actor.ObjectId,
                ActorName = actor.Name,
                ActorUpn = actor.Upn,
                ActorRole = actor.Role,
                Source = actor.Source,
                Action = ActionOf(line),
                SubscriptionId = sub?.Id ?? line.TargetSubscriptionId,
                PartnerCenterSubscriptionId = sub?.PartnerCenterSubscriptionId,
                ProductName = ChangeLogActor.Clip(sub?.FriendlyName ?? sub?.OfferName ?? line.ItemName, 256),
                QuantityBefore = quantity,
                QuantityAfter = quantity,
                StatusBefore = sub?.Status,
                StatusAfter = sub?.Status,
                Result = result,
                ResultCode = code,
                Detail = detail,
                OrderId = order.Id,
                OrderNumber = order.Number,
                CorrelationId = ChangeLogActor.Clip(actor.CorrelationId, 64),
                IpAddress = ChangeLogActor.Clip(actor.IpAddress, 64),
                UserAgent = actor.UserAgent,
            });
        }
        return entries;
    }

    /// <summary>Result codes of a request closed without changes (QTY-REJECT-01).</summary>
    public const string OrderRejectedCode = "order-rejected-no-change";

    public const string OrderWithdrawnCode = "order-withdrawn-no-change";

    /// <summary>The quantity a line asks for: 0 for a cancellation.</summary>
    public static int RequestedQuantity(OrderLine line) => line.Kind == OrderLineKind.Cancellation ? 0 : line.Quantity;

    /// <summary>The status a line asks for: "deleted" for a cancellation, otherwise the status the subscription keeps.</summary>
    public static string? RequestedStatus(OrderLine line, string? current) =>
        line.Kind == OrderLineKind.Cancellation ? "deleted" : line.Kind == OrderLineKind.NewSubscription ? "active" : current;

    /// <summary>The MS-RequestId a live operation sends: the PATCH's, or the purchase's checkout.</summary>
    public static string RequestIdOf(ProvisioningOperation op) =>
        op.Kind == OrderLineKind.NewSubscription ? ProvisioningService.DeriveRequestId(op.RequestId, "checkout") : op.RequestId.ToString();

    /// <summary>Key of the operation's single "Aplicado" row (CHANGELOG-APPLIED-01).</summary>
    public static string AppliedKey(Guid operationId) => $"op:{operationId:N}:applied";

    /// <summary>Key of the operation's single "No confirmado" row (CHANGELOG-APPLIED-01).</summary>
    public static string NotConfirmedKey(Guid operationId) => $"op:{operationId:N}:not-confirmed";

    public const string SentAcceptedCode = "partner-center-accepted";
    public const string SentNotReflectedCode = "partner-center-not-reflected";
    public const string AppliedCode = "partner-center-confirmed";
    public const string NotConfirmedCode = "partner-center-not-confirmed";
    public const string DetectedCode = "detected-in-partner-center";
    public const string DetectedDeletedCode = "detected-deleted-in-partner-center";

    private static string Licenses(int? n) => n is null ? "—" : n == 1 ? "1 licencia" : $"{n} licencias";

    private static string Change(int? before, int? after) =>
        $"{before?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "—"} → {Licenses(after)}";

    internal static string RequestedDetail(OrderLine line, int? before) => line.Kind switch
    {
        OrderLineKind.NewSubscription => $"Solicitado: compra de {Licenses(line.Quantity)}",
        OrderLineKind.Cancellation => $"Solicitado: cancelación de la suscripción ({Licenses(before)})",
        _ => $"Solicitado: {Change(before, line.Quantity)}",
    };

    internal static string SentDetail(OrderLine line, int? before, ProvisioningOperation op)
    {
        var answer = op.Status == ProvisioningStatus.Accepted
            ? "Microsoft respondió 202; pendiente de confirmación"
            : op.SourceConfirmedAt is null ? "Microsoft respondió 200; la lectura aún no lo refleja" : "Microsoft respondió 200";
        return line.Kind switch
        {
            OrderLineKind.NewSubscription => $"Enviado a Microsoft: compra de {Licenses(line.Quantity)}{(op.PartnerCenterOrderId is { } o ? $", pedido {o}" : "")} ({answer})",
            OrderLineKind.Cancellation => $"Enviado a Microsoft: cancelación de la suscripción ({answer})",
            _ => $"Enviado a Microsoft: {Change(before, line.Quantity)} ({answer})",
        };
    }

    internal static string AppliedDetail(OrderLine line, int? before, CustomerSubscription? sub) => line.Kind switch
    {
        OrderLineKind.NewSubscription => $"Aplicado en Microsoft: suscripción creada con {Licenses(sub?.Quantity ?? line.Quantity)}",
        OrderLineKind.Cancellation => $"Aplicado en Microsoft: suscripción cancelada (estado {sub?.Status ?? "deleted"})",
        _ => $"Aplicado en Microsoft: {Change(before, sub?.Quantity ?? line.Quantity)}",
    };

    internal static string NotConfirmedDetail(OrderLine line, CustomerSubscription? sub, TimeSpan window)
    {
        var minutes = (int)Math.Round(window.TotalMinutes);
        var after = minutes % 60 == 0 ? (minutes / 60 == 1 ? "1 hora" : $"{minutes / 60} horas") : $"{minutes} minutos";
        var shows = line.Kind switch
        {
            OrderLineKind.NewSubscription => sub is null || sub.PendingSourceSince is not null || sub.HasPlaceholderId
                ? "Microsoft aún no lista la suscripción" : $"Microsoft muestra {Licenses(sub.Quantity)}",
            OrderLineKind.Cancellation => $"Microsoft muestra el estado {sub?.Status ?? "desconocido"} (se esperaba deleted)",
            _ => sub is null ? "no se pudo leer la suscripción" : $"Microsoft muestra {Licenses(sub.Quantity)} (se esperaban {line.Quantity})",
        };
        return $"No confirmado en Microsoft tras {after}: {shows}. La sincronización periódica sigue comprobándolo.";
    }

    /// <summary>
    /// The person behind a write, as recorded when they asked for it (the worker itself has no HTTP context): the same name,
    /// UPN and role on every row of the order, so one user never shows with two roles.
    /// </summary>
    private static async Task<(string? Name, string? Upn, ChangeActorRole Role)> RequesterAsync(AppDbContext db, ProvisioningOperation op, CancellationToken ct)
    {
        var who = await db.SubscriptionChangeLog.AsNoTracking()
            .Where(e => e.OrderId == op.OrderId && e.ActorObjectId == op.RequestedBy && e.Result == ChangeResult.Requested)
            .Select(e => new { e.ActorName, e.ActorUpn, e.ActorRole }).FirstOrDefaultAsync(ct)
            ?? await db.SubscriptionChangeLog.AsNoTracking()
                .Where(e => e.OrderId == op.OrderId && e.ActorObjectId == op.RequestedBy && e.ActorName != null)
                .Select(e => new { e.ActorName, e.ActorUpn, e.ActorRole }).FirstOrDefaultAsync(ct);
        var role = who?.ActorRole ?? op.Trigger switch
        {
            ProvisioningTrigger.SelfService => ChangeActorRole.Customer,
            ProvisioningTrigger.Manual => ChangeActorRole.Admin,
            _ => ChangeActorRole.System,
        };
        return (who?.ActorName, who?.ActorUpn, role);
    }

    /// <summary>
    /// The outcome of one Partner Center write: <see cref="ChangeResult.Sent"/> when Microsoft answered (200 or 202), with the
    /// requested quantity and status (the confirmation is its own row), or <see cref="ChangeResult.Failed"/> with the
    /// subscription as it still is. Who started it comes from the "Solicitado" row of the same order.
    /// </summary>
    public static async Task<SubscriptionChangeLogEntry> AddResultAsync(
        AppDbContext db, ProvisioningOperation op, OrderLine line, CustomerSubscription? sub, int? quantityBefore, string? statusBefore,
        ChangeResult result, string? code, string? requestId, DateTimeOffset now, string? correlationId, CancellationToken ct)
    {
        var org = await db.Organizations.AsNoTracking().Where(o => o.Id == op.OrganizationId)
            .Select(o => new { o.Name, o.PartnerCenterTenantId }).FirstOrDefaultAsync(ct);
        var orderNumber = await db.Orders.AsNoTracking().Where(o => o.Id == op.OrderId).Select(o => o.Number).FirstOrDefaultAsync(ct);
        var who = await RequesterAsync(db, op, ct);
        var sent = result == ChangeResult.Sent;
        // Never at the same instant as an earlier step of the order, so "newest first" keeps the steps in order.
        var previous = await db.SubscriptionChangeLog.AsNoTracking().Where(e => e.OrderId == op.OrderId)
            .Select(e => (long?)e.OccurredAtMs).MaxAsync(ct);
        if (previous is { } p && now.ToUnixTimeMilliseconds() <= p)
        {
            now = DateTimeOffset.FromUnixTimeMilliseconds(p + 1);
        }
        var entry = new SubscriptionChangeLogEntry
        {
            OccurredAt = now,
            OccurredAtMs = now.ToUnixTimeMilliseconds(),
            OrganizationId = op.OrganizationId,
            OrganizationName = org?.Name,
            CustomerTenantId = org?.PartnerCenterTenantId,
            ActorObjectId = op.RequestedBy == Guid.Empty ? null : op.RequestedBy,
            ActorName = who.Name,
            ActorUpn = who.Upn,
            ActorRole = who.Role,
            Source = SourceOf(op.Trigger),
            Action = ActionOf(line),
            SubscriptionId = sub?.Id ?? line.TargetSubscriptionId,
            PartnerCenterSubscriptionId = sub?.PartnerCenterSubscriptionId ?? op.PartnerCenterSubscriptionId,
            ProductName = ChangeLogActor.Clip(sub?.FriendlyName ?? sub?.OfferName ?? line.ItemName, 256),
            QuantityBefore = quantityBefore,
            // CHANGELOG-APPLIED-01: a write that was sent records what it asked Microsoft for, never the value read before
            // Microsoft applied it; a failed one records the subscription as it still is.
            QuantityAfter = sent ? RequestedQuantity(line) : sub?.Quantity ?? quantityBefore,
            StatusBefore = statusBefore,
            StatusAfter = sent ? RequestedStatus(line, statusBefore) : sub?.Status ?? statusBefore,
            Result = result,
            ResultCode = code,
            Detail = ChangeLogActor.Clip(sent ? SentDetail(line, quantityBefore, op) : op.Error, 500),
            PartnerCenterRequestId = requestId,
            OrderId = op.OrderId,
            OrderNumber = orderNumber,
            CorrelationId = ChangeLogActor.Clip(correlationId, 64),
        };
        db.SubscriptionChangeLog.Add(entry);
        return entry;
    }

    /// <summary>
    /// CHANGELOG-APPLIED-01: a read of Microsoft (by <paramref name="confirmer"/>) shows the result of the operation. Settles
    /// it (confirmed, nothing left to check, a 202 becomes Succeeded) and adds its single "Aplicado" row, in memory: the caller
    /// saves both together. Returns false, adding nothing, when the operation was already confirmed. Two processes that confirm
    /// it at once both change the operation, so the second save fails on its concurrency stamp, and the row's unique
    /// <see cref="SubscriptionChangeLogEntry.IdempotencyKey"/> rejects a second "Aplicado" in any case.
    /// </summary>
    public static async Task<bool> ConfirmAppliedAsync(
        AppDbContext db, ProvisioningOperation op, OrderLine line, CustomerSubscription? sub, ChangeSource confirmer, DateTimeOffset now, CancellationToken ct)
    {
        if (op.SourceConfirmedAt is not null)
        {
            op.SourceCheckDueAtMs = null;
            return false;
        }
        op.SourceConfirmedAt = now;
        op.SourceCheckDueAtMs = null;
        if (op.Status == ProvisioningStatus.Accepted)
        {
            op.Status = ProvisioningStatus.Succeeded;
        }
        if (op.Mode == ProvisioningMode.Live)
        {
            await AddAppliedAsync(db, op, line, sub, confirmer, now, ct);
        }
        return true;
    }

    /// <summary>The "Aplicado" row of an operation (unless it already exists), with the same references as its "Enviado" row.</summary>
    public static async Task<SubscriptionChangeLogEntry?> AddAppliedAsync(
        AppDbContext db, ProvisioningOperation op, OrderLine line, CustomerSubscription? sub, ChangeSource confirmer, DateTimeOffset now,
        CancellationToken ct, string? detail = null)
    {
        var key = AppliedKey(op.Id);
        if (await HasKeyAsync(db, key, ct))
        {
            return null;
        }
        var sent = await SentEntryAsync(db, op, ct);
        int? before = sent?.QuantityBefore ?? (line.Kind == OrderLineKind.NewSubscription ? 0 : line.PreviousQuantity);
        var entry = await StepAsync(db, op, line, sub, sent, confirmer, now, ct);
        entry.QuantityBefore = before;
        entry.QuantityAfter = sub?.Quantity ?? RequestedQuantity(line);
        entry.StatusBefore = sent?.StatusBefore ?? (line.Kind == OrderLineKind.NewSubscription ? null : sub?.Status);
        entry.StatusAfter = sub?.Status ?? RequestedStatus(line, null);
        entry.Result = ChangeResult.Applied;
        entry.ResultCode = AppliedCode;
        entry.Detail = ChangeLogActor.Clip(detail ?? AppliedDetail(line, before, sub), 500);
        entry.IdempotencyKey = key;
        db.SubscriptionChangeLog.Add(entry);
        // NOTIFY-EMAIL-01: the action is now applied in Microsoft: its email to the customer's Global Administrators is
        // queued in the same save, once per operation. A notification problem never changes the outcome of the write.
        try
        {
            await Notifications.LicenseActionNotification.AddForAppliedAsync(db, op, line, entry, sent, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            System.Diagnostics.Trace.TraceWarning($"Could not queue the license action notification of operation {op.Id}: {ex.GetType().Name}");
        }
        return entry;
    }

    /// <summary>
    /// CHANGELOG-APPLIED-01: the reconciler's window (<paramref name="window"/>) ended and Microsoft still does not show the
    /// result: one "No confirmado" row per operation, with what Microsoft shows. A later confirmation still adds "Aplicado".
    /// </summary>
    public static async Task<SubscriptionChangeLogEntry?> AddNotConfirmedAsync(
        AppDbContext db, ProvisioningOperation op, OrderLine line, CustomerSubscription? sub, ChangeSource confirmer, DateTimeOffset now,
        TimeSpan window, CancellationToken ct)
    {
        var key = NotConfirmedKey(op.Id);
        if (op.Mode != ProvisioningMode.Live || await HasKeyAsync(db, key, ct))
        {
            return null;
        }
        var sent = await SentEntryAsync(db, op, ct);
        var entry = await StepAsync(db, op, line, sub, sent, confirmer, now, ct);
        entry.QuantityBefore = sent?.QuantityBefore ?? (line.Kind == OrderLineKind.NewSubscription ? 0 : line.PreviousQuantity);
        entry.QuantityAfter = line.Kind == OrderLineKind.NewSubscription && (sub is null || sub.PendingSourceSince is not null) ? null : sub?.Quantity;
        entry.StatusBefore = sent?.StatusBefore;
        entry.StatusAfter = sub?.Status;
        entry.Result = ChangeResult.NotConfirmed;
        entry.ResultCode = NotConfirmedCode;
        entry.Detail = ChangeLogActor.Clip(NotConfirmedDetail(line, sub, window), 500);
        entry.IdempotencyKey = key;
        db.SubscriptionChangeLog.Add(entry);
        return entry;
    }

    private static async Task<bool> HasKeyAsync(AppDbContext db, string key, CancellationToken ct) =>
        db.SubscriptionChangeLog.Local.Any(e => e.IdempotencyKey == key) ||
        await db.SubscriptionChangeLog.AsNoTracking().AnyAsync(e => e.IdempotencyKey == key, ct);

    /// <summary>The operation's "Enviado a Microsoft" row (saved, or added in this same unit of work).</summary>
    private static async Task<SubscriptionChangeLogEntry?> SentEntryAsync(AppDbContext db, ProvisioningOperation op, CancellationToken ct)
    {
        var requestId = RequestIdOf(op);
        return db.SubscriptionChangeLog.Local.LastOrDefault(e => e.OrderId == op.OrderId && e.PartnerCenterRequestId == requestId && e.Result == ChangeResult.Sent)
            ?? await db.SubscriptionChangeLog.AsNoTracking()
                .Where(e => e.OrderId == op.OrderId && e.PartnerCenterRequestId == requestId && e.Result == ChangeResult.Sent)
                .OrderByDescending(e => e.OccurredAtMs).FirstOrDefaultAsync(ct);
    }

    /// <summary>A confirmation step: the system process that read Microsoft, with the order's references and the write's request ID.</summary>
    private static async Task<SubscriptionChangeLogEntry> StepAsync(
        AppDbContext db, ProvisioningOperation op, OrderLine line, CustomerSubscription? sub, SubscriptionChangeLogEntry? sent,
        ChangeSource confirmer, DateTimeOffset now, CancellationToken ct)
    {
        var org = await db.Organizations.AsNoTracking().Where(o => o.Id == op.OrganizationId)
            .Select(o => new { o.Name, o.PartnerCenterTenantId }).FirstOrDefaultAsync(ct);
        var orderNumber = sent?.OrderNumber ?? await db.Orders.AsNoTracking().Where(o => o.Id == op.OrderId).Select(o => o.Number).FirstOrDefaultAsync(ct);
        // Always after the row it confirms, so "newest first" lists it above its "Enviado a Microsoft".
        var at = sent is not null && now.ToUnixTimeMilliseconds() <= sent.OccurredAtMs ? DateTimeOffset.FromUnixTimeMilliseconds(sent.OccurredAtMs + 1) : now;
        return new SubscriptionChangeLogEntry
        {
            OccurredAt = at,
            OccurredAtMs = at.ToUnixTimeMilliseconds(),
            OrganizationId = op.OrganizationId,
            OrganizationName = org?.Name,
            CustomerTenantId = org?.PartnerCenterTenantId,
            ActorRole = ChangeActorRole.System,
            Source = confirmer,
            Action = ActionOf(line),
            SubscriptionId = sub?.Id ?? line.TargetSubscriptionId ?? sent?.SubscriptionId,
            PartnerCenterSubscriptionId = sub is { HasPlaceholderId: false } ? sub.PartnerCenterSubscriptionId : op.PartnerCenterSubscriptionId ?? sent?.PartnerCenterSubscriptionId,
            ProductName = ChangeLogActor.Clip(sub?.FriendlyName ?? sub?.OfferName ?? sent?.ProductName ?? line.ItemName, 256),
            PartnerCenterRequestId = RequestIdOf(op),
            OrderId = op.OrderId,
            OrderNumber = orderNumber,
            // The write's own correlation (its order), so every step of the change shares it.
            CorrelationId = ChangeLogActor.Clip(sent?.CorrelationId ?? op.OrderId.ToString(), 64),
        };
    }

    /// <summary>
    /// A sync found the subscription different from the local copy: a change made outside the portal (in Partner Center, by
    /// Microsoft or by another tool). CHANGELOG-APPLIED-01: it is recorded as <see cref="ChangeResult.Detected"/>, never as a
    /// cancellation or a license change the platform executed: a subscription Microsoft reports deleted is a
    /// <see cref="ChangeAction.StatusChange"/> "Detectado en Microsoft: eliminada" (unlike one that is not found at all,
    /// <see cref="AddMissing"/>).
    /// </summary>
    public static void AddDetected(
        AppDbContext db, SyncedOrganization org, CustomerSubscription sub, int quantityBefore, string? statusBefore, DateTimeOffset now, string? correlationId,
        ChangeSource source = ChangeSource.PartnerCenterSync)
    {
        ChangeAction action;
        string code, detail;
        if (!string.Equals(sub.Status, statusBefore, StringComparison.OrdinalIgnoreCase))
        {
            action = ChangeAction.StatusChange;
            var deleted = string.Equals(sub.Status, "deleted", StringComparison.OrdinalIgnoreCase);
            code = deleted ? DetectedDeletedCode : DetectedCode;
            detail = deleted
                ? "Detectado en Microsoft: eliminada (Partner Center la reporta con estado deleted; la plataforma no envió esta cancelación)"
                : $"Detectado en Microsoft: estado {statusBefore ?? "—"} → {sub.Status ?? "—"}";
            if (sub.Quantity != quantityBefore)
            {
                detail += $"; {Change(quantityBefore, sub.Quantity)}";
            }
        }
        else if (sub.Quantity != quantityBefore)
        {
            action = sub.Quantity > quantityBefore ? ChangeAction.Increase : ChangeAction.Decrease;
            code = DetectedCode;
            detail = $"Detectado en Microsoft: {Change(quantityBefore, sub.Quantity)} (cambio hecho fuera del portal)";
        }
        else
        {
            // Other fields (names, dates, renewal) are mirrored but are not customer-visible changes.
            return;
        }
        db.SubscriptionChangeLog.Add(new SubscriptionChangeLogEntry
        {
            OccurredAt = now,
            OccurredAtMs = now.ToUnixTimeMilliseconds(),
            OrganizationId = org.Id,
            OrganizationName = org.Name,
            CustomerTenantId = org.TenantId,
            ActorRole = ChangeActorRole.System,
            Source = source,
            Action = action,
            SubscriptionId = sub.Id,
            PartnerCenterSubscriptionId = sub.PartnerCenterSubscriptionId,
            ProductName = ChangeLogActor.Clip(sub.FriendlyName ?? sub.OfferName, 256),
            QuantityBefore = quantityBefore,
            QuantityAfter = sub.Quantity,
            StatusBefore = statusBefore,
            StatusAfter = sub.Status,
            Result = ChangeResult.Detected,
            ResultCode = code,
            Detail = ChangeLogActor.Clip(detail, 500),
            CorrelationId = ChangeLogActor.Clip(correlationId, 64),
        });
    }

    /// <summary>
    /// QTY-REJECT-01: a sync found that Partner Center no longer has the subscription (not listed and 404 by ID). Recorded
    /// so a subscription that leaves "Mis suscripciones" always has a reason in the log.
    /// </summary>
    public static void AddMissing(
        AppDbContext db, SyncedOrganization org, CustomerSubscription sub, DateTimeOffset now, string? correlationId,
        ChangeSource source = ChangeSource.PartnerCenterSync) =>
        db.SubscriptionChangeLog.Add(new SubscriptionChangeLogEntry
        {
            OccurredAt = now,
            OccurredAtMs = now.ToUnixTimeMilliseconds(),
            OrganizationId = org.Id,
            OrganizationName = org.Name,
            CustomerTenantId = org.TenantId,
            ActorRole = ChangeActorRole.System,
            Source = source,
            Action = ChangeAction.StatusChange,
            SubscriptionId = sub.Id,
            PartnerCenterSubscriptionId = sub.PartnerCenterSubscriptionId,
            ProductName = ChangeLogActor.Clip(sub.FriendlyName ?? sub.OfferName, 256),
            QuantityBefore = sub.Quantity,
            QuantityAfter = sub.Quantity,
            StatusBefore = sub.Status,
            StatusAfter = "missing",
            Result = ChangeResult.Detected,
            ResultCode = MissingCode,
            Detail = "No encontrada en Microsoft: Partner Center ya no la lista y responde 404 al leerla por ID (no es una cancelación de la plataforma).",
            CorrelationId = ChangeLogActor.Clip(correlationId, 64),
        });

    public const string MissingCode = "subscription-missing-in-partner-center";

    /// <summary>
    /// The results the portal's own writes are waiting to see for this organization (not yet confirmed): the ones the
    /// reconciler still checks and, CHANGELOG-APPLIED-01, the ones it gave up on ("No confirmado") within
    /// <paramref name="lateWindow"/>, so a later sync records them as "Aplicado" instead of a change detected in Microsoft.
    /// Operations from before SYNC-ONLINE-01 (never checked) are not included.
    /// </summary>
    public static async Task<ExpectedResults> ExpectedResultsAsync(
        AppDbContext db, Guid organizationId, DateTimeOffset now, TimeSpan lateWindow, CancellationToken ct)
    {
        var rows = await db.ProvisioningOperations.AsNoTracking()
            .Where(p => p.OrganizationId == organizationId && p.Mode == ProvisioningMode.Live && p.Kind != OrderLineKind.NewSubscription &&
                        p.SourceConfirmedAt == null &&
                        (p.SourceCheckDueAtMs != null ||
                         (p.SourceChecks > 0 && (p.Status == ProvisioningStatus.Accepted || p.Status == ProvisioningStatus.Succeeded))))
            .Join(db.OrderLines.AsNoTracking(), p => p.OrderLineId, l => l.Id,
                (p, l) => new { p.Id, p.SourceCheckDueAtMs, p.CompletedAt, p.CreatedAt, l.TargetSubscriptionId, l.Kind, l.Quantity })
            .Where(x => x.TargetSubscriptionId != null)
            .ToListAsync(ct);
        // In memory: DateTimeOffset comparisons are not portable to SQLite.
        var pending = rows.Where(r => r.SourceCheckDueAtMs != null || (r.CompletedAt ?? r.CreatedAt) >= now - lateWindow)
            .OrderBy(r => r.CompletedAt ?? r.CreatedAt)
            .Select(r => new PendingConfirmation(r.Id, r.TargetSubscriptionId!.Value, r.Kind, r.Kind == OrderLineKind.Cancellation ? 0 : r.Quantity))
            .ToList();
        return pending.Count == 0 ? ExpectedResults.None : new ExpectedResults(pending);
    }
}
