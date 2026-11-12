using System.Text.Json;
using CspCommerce.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace CspCommerce.Api.Notifications;

/// <summary>Who a notification is for: the partner's staff (operations channel) or the customer organization's people.</summary>
public enum NotificationAudience
{
    Partner,
    Customer,
}

/// <summary>A domain event worth telling someone about. Stored in the outbox in the same transaction as the change.</summary>
public interface INotificationEvent
{
    /// <summary>The organization the event belongs to; null only for an access request without organization (partner-only).</summary>
    Guid? OrganizationId { get; }
}

/// <summary>A customer user submitted an order that a customer administrator must approve.</summary>
public sealed record OrderNeedsCustomerApproval(Guid OrganizationId, Guid OrderId, string OrderNumber, decimal TotalUsd, Guid? SubmittedBy) : INotificationEvent
{
    Guid? INotificationEvent.OrganizationId => OrganizationId;
}

/// <summary>An order reached partner review (submitted by a customer admin, or approved by one).</summary>
public sealed record OrderSubmitted(Guid OrganizationId, Guid OrderId, string OrderNumber, decimal TotalUsd) : INotificationEvent
{
    Guid? INotificationEvent.OrganizationId => OrganizationId;
}

/// <summary>The partner approved an order.</summary>
public sealed record OrderApproved(Guid OrganizationId, Guid OrderId, string OrderNumber, Guid? SubmittedBy) : INotificationEvent
{
    Guid? INotificationEvent.OrganizationId => OrganizationId;
}

/// <summary>An order was rejected by a customer administrator or by the partner, with its reason.</summary>
public sealed record OrderRejected(Guid OrganizationId, Guid OrderId, string OrderNumber, string? Reason, bool ByPartner, Guid? SubmittedBy) : INotificationEvent
{
    Guid? INotificationEvent.OrganizationId => OrganizationId;
}

/// <summary>Provisioning in Partner Center finished, successfully or not.</summary>
public sealed record OrderProvisioningFinished(Guid OrganizationId, Guid OrderId, string OrderNumber, bool Succeeded, Guid? SubmittedBy) : INotificationEvent
{
    Guid? INotificationEvent.OrganizationId => OrganizationId;
}

/// <summary>
/// A user without membership asked for access: automatically for their own tenant's organization, or through the form,
/// possibly with no organization yet (then only the partner can see it, ADR 0004 / RLS).
/// </summary>
public sealed record AccessRequested(Guid? OrganizationId, Guid AccessRequestId, string? DisplayName, string? UserPrincipalName,
    string? RequestedCompanyName = null, string? Message = null) : INotificationEvent;

/// <summary>A monthly statement was issued (certified) to the customer.</summary>
public sealed record StatementIssued(Guid OrganizationId, Guid StatementId, string StatementNumber, decimal TotalUsd) : INotificationEvent
{
    Guid? INotificationEvent.OrganizationId => OrganizationId;
}

/// <summary>The support chat handed a request to the partner's first line (SUPPORT-01).</summary>
public sealed record SupportCaseOpened(Guid OrganizationId, Guid CaseId, string CaseNumber, string Subject, string? Product, string Severity, string? RequestedByName) : INotificationEvent
{
    Guid? INotificationEvent.OrganizationId => OrganizationId;
}

public enum SupportCaseUpdateKind
{
    /// <summary>An agent answered in the chat (internal notes never notify).</summary>
    AgentReplied,
    Resolved,

    /// <summary>The case went to L2/L3.</summary>
    Escalated,
}

/// <summary>
/// Something the customer who opened a support case should know (SUPPORT-02). Only that customer is notified: support
/// conversations are personal, not the organization's.
/// </summary>
public sealed record SupportCaseUpdated(
    Guid OrganizationId, Guid CaseId, string CaseNumber, string Subject, SupportCaseUpdateKind Kind, string Level, Guid? RequestedBy, string? RequestedByEmail)
    : INotificationEvent
{
    Guid? INotificationEvent.OrganizationId => OrganizationId;
}

public enum OutboxStatus
{
    Pending,
    Sent,
    Failed,
}

/// <summary>
/// Transactional outbox row (Diagnóstico BE-10): written by the same <c>SaveChanges</c> as the change it describes, then
/// delivered by <see cref="NotificationOutboxWorker"/> with retries. Scheduling fields are Unix milliseconds so every
/// provider can compare and order them.
/// </summary>
public class OutboxMessage
{
    public const int MaxErrorLength = 2000;

    public Guid Id { get; set; } = Guid.NewGuid();
    public required string Type { get; set; }
    public required string Payload { get; set; }
    /// <summary>Null only for a partner-side event without organization (an access request from the form).</summary>
    public Guid? OrganizationId { get; set; }
    public string? CorrelationId { get; set; }
    public long OccurredAtMs { get; set; }
    public OutboxStatus Status { get; set; } = OutboxStatus.Pending;
    public int Attempts { get; set; }
    public long NextAttemptAtMs { get; set; }
    public long? LockedUntilMs { get; set; }
    public DateTimeOffset? ProcessedAt { get; set; }
    public string? LastError { get; set; }

    /// <summary>Channels that already delivered this message, so a retry does not send it twice on them.</summary>
    public string? CompletedChannels { get; set; }

    public static OutboxMessage For(INotificationEvent evt, DateTimeOffset now, string? correlationId)
    {
        var ms = now.ToUnixTimeMilliseconds();
        return new OutboxMessage
        {
            Type = evt.GetType().Name,
            Payload = JsonSerializer.Serialize(evt, evt.GetType(), NotificationEventTypes.Json),
            OrganizationId = evt.OrganizationId,
            CorrelationId = correlationId,
            OccurredAtMs = ms,
            NextAttemptAtMs = ms,
        };
    }
}

public static class NotificationEventTypes
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static readonly Dictionary<string, Type> Types = new[]
    {
        typeof(OrderNeedsCustomerApproval), typeof(OrderSubmitted), typeof(OrderApproved), typeof(OrderRejected),
        typeof(OrderProvisioningFinished), typeof(AccessRequested), typeof(StatementIssued), typeof(SupportCaseOpened), typeof(SupportCaseUpdated),
    }.ToDictionary(t => t.Name);

    public static INotificationEvent? Deserialize(OutboxMessage message) =>
        Types.TryGetValue(message.Type, out var type) ? JsonSerializer.Deserialize(message.Payload, type, Json) as INotificationEvent : null;

    /// <summary>
    /// Domain events implied by the pending changes: order status transitions, new access requests and issued statements.
    /// Deriving them from the change tracker means every path (endpoints, provisioning, recovery) raises them, in the
    /// same transaction as the change.
    /// </summary>
    public static List<INotificationEvent> FromChanges(ChangeTracker changes)
    {
        var events = new List<INotificationEvent>();
        foreach (var entry in changes.Entries<Order>())
        {
            if (StatusChanged(entry, o => o.Status) is not { } status)
            {
                continue;
            }
            var o = entry.Entity;
            INotificationEvent? evt = status switch
            {
                OrderStatus.PendingCustomerApproval => new OrderNeedsCustomerApproval(o.OrganizationId, o.Id, o.Number, o.TotalUsd, o.SubmittedBy),
                OrderStatus.PendingPartnerReview => new OrderSubmitted(o.OrganizationId, o.Id, o.Number, o.TotalUsd),
                OrderStatus.Approved => new OrderApproved(o.OrganizationId, o.Id, o.Number, o.SubmittedBy),
                OrderStatus.Rejected => new OrderRejected(o.OrganizationId, o.Id, o.Number, o.RejectionReason, o.PartnerReviewedAt is not null, o.SubmittedBy),
                OrderStatus.Provisioned => new OrderProvisioningFinished(o.OrganizationId, o.Id, o.Number, true, o.SubmittedBy),
                OrderStatus.ProvisioningFailed => new OrderProvisioningFinished(o.OrganizationId, o.Id, o.Number, false, o.SubmittedBy),
                _ => null,
            };
            if (evt is not null)
            {
                events.Add(evt);
            }
        }
        // New requests, and decided ones the user opens again from the form.
        foreach (var entry in changes.Entries<AccessRequest>().Where(e => StatusChanged(e, r => r.Status) == AccessRequestStatus.Pending))
        {
            var r = entry.Entity;
            events.Add(new AccessRequested(r.OrganizationId, r.Id, r.DisplayName, r.UserPrincipalName, r.RequestedCompanyName, r.Message));
        }
        foreach (var entry in changes.Entries<CustomerStatement>())
        {
            if (StatusChanged(entry, s => s.Status) == StatementStatus.Issued)
            {
                var s = entry.Entity;
                events.Add(new StatementIssued(s.OrganizationId, s.Id, s.Number, s.RevenueUsd));
            }
        }
        foreach (var entry in changes.Entries<SupportCase>().Where(e => e.State == EntityState.Added))
        {
            var c = entry.Entity;
            events.Add(new SupportCaseOpened(c.OrganizationId, c.Id, c.Number, c.Subject, c.Product, c.Severity.ToString(), c.RequestedByName));
        }
        return events;
    }

    private static TStatus? StatusChanged<TEntity, TStatus>(EntityEntry<TEntity> entry, System.Linq.Expressions.Expression<Func<TEntity, TStatus>> status)
        where TEntity : class where TStatus : struct, Enum
    {
        var property = entry.Property(status);
        return entry.State switch
        {
            EntityState.Added => property.CurrentValue,
            EntityState.Modified when !EqualityComparer<TStatus>.Default.Equals(property.OriginalValue, property.CurrentValue) => property.CurrentValue,
            _ => null,
        };
    }
}
