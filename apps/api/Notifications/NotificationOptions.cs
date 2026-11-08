namespace CspCommerce.Api.Notifications;

/// <summary>Notifications (Diagnóstico BE-10). Every external channel is off by default; the log channel is on.</summary>
public sealed class NotificationOptions
{
    public const string Section = "Notifications";

    /// <summary>Portal base URL used for the links in messages (e.g. https://portal.example.com). Empty = no links.</summary>
    public string PortalBaseUrl { get; set; } = "";

    /// <summary>Culture for amounts and dates in the templates.</summary>
    public string Culture { get; set; } = "es-GT";

    /// <summary>Brand shown in subjects and cards.</summary>
    public string BrandName { get; set; } = "CSP Commerce Hub";

    /// <summary>Partner mailboxes for partner-side events (new orders to review, access requests).</summary>
    public string[] PartnerRecipients { get; set; } = [];

    public OutboxWorkerOptions Worker { get; set; } = new();
    public EmailChannelOptions Email { get; set; } = new();
    public TeamsChannelOptions Teams { get; set; } = new();
    public LogChannelOptions Log { get; set; } = new();
}

public sealed class OutboxWorkerOptions
{
    public bool Enabled { get; set; } = true;
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(15);
    public int BatchSize { get; set; } = 20;

    /// <summary>After this many failed attempts a message is parked as Failed (dead letter) and no longer retried.</summary>
    public int MaxAttempts { get; set; } = 8;

    /// <summary>First retry delay; doubles on every failure up to <see cref="MaxRetryDelay"/>.</summary>
    public TimeSpan BaseRetryDelay { get; set; } = TimeSpan.FromSeconds(30);
    public TimeSpan MaxRetryDelay { get; set; } = TimeSpan.FromHours(1);

    /// <summary>How long a replica holds a message it is delivering before another replica may take it over.</summary>
    public TimeSpan LockDuration { get; set; } = TimeSpan.FromMinutes(5);
}

/// <summary>Email through Microsoft Graph <c>sendMail</c> (application permission Mail.Send, scoped to the sender mailbox).</summary>
public sealed class EmailChannelOptions
{
    public bool Enabled { get; set; }

    /// <summary>Object ID or UPN of the mailbox that sends (e.g. notificaciones@partner.com).</summary>
    public string SenderUserId { get; set; } = "";

    public string GraphBaseUrl { get; set; } = "https://graph.microsoft.com/v1.0/";
    public bool SaveToSentItems { get; set; }
}

/// <summary>Partner-side events posted to a Teams channel through an incoming webhook (Workflows) as an Adaptive Card.</summary>
public sealed class TeamsChannelOptions
{
    public bool Enabled { get; set; }

    /// <summary>Webhook URL. It is a secret: set it from Key Vault or a container app secret, never in appsettings.</summary>
    public string WebhookUrl { get; set; } = "";
}

public sealed class LogChannelOptions
{
    /// <summary>Writes every notification to the application log (development and tests; harmless in production).</summary>
    public bool Enabled { get; set; } = true;
}
