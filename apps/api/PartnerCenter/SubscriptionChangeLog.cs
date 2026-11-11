using System.Security.Claims;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Persistence;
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

/// <summary>Writes of the change log while a portal write is still being confirmed in Partner Center (SYNC-ONLINE-01).</summary>
public sealed class ExpectedResults(IReadOnlyDictionary<Guid, (OrderLineKind Kind, int Quantity)> bySubscription)
{
    public static readonly ExpectedResults None = new(new Dictionary<Guid, (OrderLineKind, int)>());

    /// <summary>Whether the subscription now shows the result of a write the portal sent itself.</summary>
    public bool Matches(CustomerSubscription sub) =>
        bySubscription.TryGetValue(sub.Id, out var e) &&
        (e.Kind == OrderLineKind.Cancellation
            ? string.Equals(sub.Status, "deleted", StringComparison.OrdinalIgnoreCase)
            : sub.Quantity == e.Quantity);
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
        AppDbContext db, ChangeLogActor actor, Order order, DateTimeOffset now, CancellationToken ct, ChangeResult result = ChangeResult.Pending,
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
                QuantityBefore = line.Kind == OrderLineKind.NewSubscription ? 0 : line.PreviousQuantity ?? sub?.Quantity,
                QuantityAfter = line.Kind == OrderLineKind.Cancellation ? 0 : line.Quantity,
                StatusBefore = sub?.Status,
                Result = result,
                ResultCode = code,
                OrderId = order.Id,
                OrderNumber = order.Number,
                CorrelationId = ChangeLogActor.Clip(actor.CorrelationId, 64),
                IpAddress = ChangeLogActor.Clip(actor.IpAddress, 64),
                UserAgent = actor.UserAgent,
            });
        }
    }

    /// <summary>
    /// The outcome of one Partner Center write (or of its confirmation by the reconciler): who started it (from the
    /// operation's trigger), before and after quantities, result, code and the MS-RequestId that was sent.
    /// </summary>
    public static async Task AddResultAsync(
        AppDbContext db, ProvisioningOperation op, OrderLine line, CustomerSubscription? sub, int? quantityBefore, string? statusBefore,
        ChangeResult result, string? code, string? requestId, DateTimeOffset now, string? correlationId, CancellationToken ct)
    {
        var org = await db.Organizations.AsNoTracking().Where(o => o.Id == op.OrganizationId)
            .Select(o => new { o.Name, o.PartnerCenterTenantId }).FirstOrDefaultAsync(ct);
        var orderNumber = await db.Orders.AsNoTracking().Where(o => o.Id == op.OrderId).Select(o => o.Number).FirstOrDefaultAsync(ct);
        // The person behind the write, as recorded when they asked for it (the worker itself has no HTTP context).
        var who = await db.SubscriptionChangeLog.AsNoTracking()
            .Where(e => e.OrderId == op.OrderId && e.ActorObjectId == op.RequestedBy && e.ActorName != null)
            .Select(e => new { e.ActorName, e.ActorUpn, e.ActorRole }).FirstOrDefaultAsync(ct);
        var role = op.Trigger switch
        {
            ProvisioningTrigger.SelfService => ChangeActorRole.Customer,
            ProvisioningTrigger.Manual => ChangeActorRole.Admin,
            _ => ChangeActorRole.System,
        };
        db.SubscriptionChangeLog.Add(new SubscriptionChangeLogEntry
        {
            OccurredAt = now,
            OccurredAtMs = now.ToUnixTimeMilliseconds(),
            OrganizationId = op.OrganizationId,
            OrganizationName = org?.Name,
            CustomerTenantId = org?.PartnerCenterTenantId,
            ActorObjectId = op.RequestedBy == Guid.Empty ? null : op.RequestedBy,
            ActorName = who?.ActorName,
            ActorUpn = who?.ActorUpn,
            ActorRole = role,
            Source = SourceOf(op.Trigger),
            Action = ActionOf(line),
            SubscriptionId = sub?.Id ?? line.TargetSubscriptionId,
            PartnerCenterSubscriptionId = sub?.PartnerCenterSubscriptionId ?? op.PartnerCenterSubscriptionId,
            ProductName = ChangeLogActor.Clip(sub?.FriendlyName ?? sub?.OfferName ?? line.ItemName, 256),
            QuantityBefore = quantityBefore,
            QuantityAfter = sub?.Quantity ?? (line.Kind == OrderLineKind.Cancellation ? 0 : line.Quantity),
            StatusBefore = statusBefore,
            StatusAfter = sub?.Status,
            Result = result,
            ResultCode = code,
            Detail = ChangeLogActor.Clip(op.Error, 500),
            PartnerCenterRequestId = requestId,
            OrderId = op.OrderId,
            OrderNumber = orderNumber,
            CorrelationId = ChangeLogActor.Clip(correlationId, 64),
        });
    }

    /// <summary>A sync found the subscription different from the local copy: a change made in Partner Center (or by Microsoft).</summary>
    public static void AddDetected(
        AppDbContext db, SyncedOrganization org, CustomerSubscription sub, int quantityBefore, string? statusBefore, DateTimeOffset now, string? correlationId)
    {
        ChangeAction action;
        if (sub.Quantity != quantityBefore)
        {
            action = sub.Quantity > quantityBefore ? ChangeAction.Increase : ChangeAction.Decrease;
        }
        else if (!string.Equals(sub.Status, statusBefore, StringComparison.OrdinalIgnoreCase))
        {
            action = string.Equals(sub.Status, "deleted", StringComparison.OrdinalIgnoreCase) ? ChangeAction.Cancellation : ChangeAction.StatusChange;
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
            Source = ChangeSource.PartnerCenterSync,
            Action = action,
            SubscriptionId = sub.Id,
            PartnerCenterSubscriptionId = sub.PartnerCenterSubscriptionId,
            ProductName = ChangeLogActor.Clip(sub.FriendlyName ?? sub.OfferName, 256),
            QuantityBefore = quantityBefore,
            QuantityAfter = sub.Quantity,
            StatusBefore = statusBefore,
            StatusAfter = sub.Status,
            Result = ChangeResult.Succeeded,
            CorrelationId = ChangeLogActor.Clip(correlationId, 64),
        });
    }

    /// <summary>The results the portal's own writes are waiting to see for this organization (not yet confirmed).</summary>
    public static async Task<ExpectedResults> ExpectedResultsAsync(AppDbContext db, Guid organizationId, CancellationToken ct)
    {
        var rows = await db.ProvisioningOperations.AsNoTracking()
            .Where(p => p.OrganizationId == organizationId && p.Mode == ProvisioningMode.Live && p.SourceCheckDueAtMs != null &&
                        p.Kind != OrderLineKind.NewSubscription)
            .Join(db.OrderLines.AsNoTracking(), p => p.OrderLineId, l => l.Id, (p, l) => new { l.TargetSubscriptionId, l.Kind, l.Quantity })
            .Where(x => x.TargetSubscriptionId != null)
            .ToListAsync(ct);
        return rows.Count == 0 ? ExpectedResults.None
            : new ExpectedResults(rows.GroupBy(r => r.TargetSubscriptionId!.Value).ToDictionary(g => g.Key, g => (g.Last().Kind, g.Last().Quantity)));
    }
}
