namespace CspCommerce.Api.Domain;

public enum SupportConversationStatus
{
    /// <summary>The customer is talking to the assistant.</summary>
    Open,

    /// <summary>A case was opened; the partner's agents answer in the same thread.</summary>
    Escalated,
    Closed,
}

public enum SupportMessageRole
{
    Customer,
    Assistant,

    /// <summary>A person from the partner's support team.</summary>
    Agent,

    /// <summary>Written by the platform (case opened, escalated, resolved).</summary>
    System,
}

public enum SupportCaseStatus
{
    New,
    InProgress,
    WaitingCustomer,
    Resolved,
    Closed,
}

/// <summary>Who works the case: the reseller's first line (L1) or the ITSM tool's specialist lines (L2, L3).</summary>
public enum SupportLevel
{
    L1 = 1,
    L2 = 2,
    L3 = 3,
}

public enum SupportSeverity
{
    Low,
    Medium,
    High,
    Critical,
}

/// <summary>One chat thread between a customer user and support: first the assistant, then the partner's agents.</summary>
public class SupportConversation : Entity
{
    public Guid OrganizationId { get; set; }
    public Guid UserObjectId { get; set; }
    public string? UserName { get; set; }
    public string? UserEmail { get; set; }
    public SupportConversationStatus Status { get; set; } = SupportConversationStatus.Open;
    public DateTimeOffset LastMessageAt { get; set; }

    /// <summary>
    /// Technology the customer chose at the start of the chat (SUPPORT-05): Microsoft 365 or Azure. It picks the plan
    /// whose session limit and activity matrix apply; null in conversations started before the selector.
    /// </summary>
    public ManagedServiceLine? Technology { get; set; }

    /// <summary>Messages written so far; the next message takes the following <see cref="SupportMessage.Sequence"/>.</summary>
    public int MessageCount { get; set; }
}

public class SupportMessage : Entity
{
    public const int BodyMaxLength = 8000;

    public Guid ConversationId { get; set; }

    /// <summary>Copied from the conversation so row-level security isolates messages without a join.</summary>
    public Guid OrganizationId { get; set; }

    /// <summary>Position in the conversation. Messages saved together share a timestamp, so this is the order.</summary>
    public int Sequence { get; set; }
    public SupportMessageRole Role { get; set; }
    public required string Body { get; set; }
    public string? AuthorName { get; set; }

    /// <summary>A note between agents: never shown to the customer.</summary>
    public bool IsInternal { get; set; }
}

/// <summary>A request the assistant could not solve, queued for the partner's first line (L1).</summary>
public class SupportCase : Entity
{
    public const int SubjectMaxLength = 200;
    public const int SummaryMaxLength = 4000;

    public Guid OrganizationId { get; set; }
    public Guid ConversationId { get; set; }

    /// <summary>Human-readable number, e.g. SUP-261111-4F2A9C.</summary>
    public required string Number { get; set; }
    public required string Subject { get; set; }
    public string? Summary { get; set; }

    /// <summary>Product area the request is about, e.g. "Exchange Online" or "Azure".</summary>
    public string? Product { get; set; }
    public SupportSeverity Severity { get; set; } = SupportSeverity.Medium;
    public SupportCaseStatus Status { get; set; } = SupportCaseStatus.New;
    public SupportLevel Level { get; set; } = SupportLevel.L1;

    public Guid? RequestedBy { get; set; }
    public string? RequestedByName { get; set; }
    public string? RequestedByEmail { get; set; }

    public Guid? AssignedTo { get; set; }
    public string? AssignedToName { get; set; }

    /// <summary>Ticket in the ITSM tool once the case is escalated to L2/L3.</summary>
    public string? ExternalSystem { get; set; }
    public string? ExternalTicketId { get; set; }
    public string? ExternalTicketUrl { get; set; }
    public DateTimeOffset? EscalatedAt { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
}
