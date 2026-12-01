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

/// <summary>How email leaves the API (NOTIFY-EMAIL-01).</summary>
public enum EmailProvider
{
    /// <summary>Azure Communication Services Email with the API's managed identity (no connection string or key).</summary>
    Acs,

    /// <summary>Microsoft Graph <c>sendMail</c> (application permission Mail.Send, scoped to the sender mailbox; BE-10).</summary>
    Graph,
}

/// <summary>
/// Email notifications. Off by default (<c>Notifications:Email:Enabled</c>). NOTIFY-EMAIL-01: with <see cref="EmailProvider.Acs"/>
/// (the default) every license action applied in Partner Center is mailed to the customer's Global Administrators; with
/// <see cref="EmailProvider.Graph"/> the BE-10 events are mailed too, as before.
/// </summary>
public sealed class EmailChannelOptions
{
    public bool Enabled { get; set; }

    public EmailProvider Provider { get; set; } = EmailProvider.Acs;

    /// <summary>ACS: sender address of the linked domain, e.g. DoNotReply@&lt;guid&gt;.azurecomm.net (Azure managed domain).</summary>
    public string Sender { get; set; } = "";

    /// <summary>ACS: endpoint of the Communication Services resource, e.g. https://acs-cspch-dev.unitedstates.communication.azure.com.</summary>
    public string AcsEndpoint { get; set; } = "";

    /// <summary>
    /// Optional, for tests in dev: when not empty, only these recipients get email; an entry starting with <c>@</c> allows a
    /// whole domain (e.g. <c>@contoso.com</c>). Everyone else is left out and, if nobody is left, the notification is skipped.
    /// </summary>
    public string[] RecipientAllowlist { get; set; } = [];

    /// <summary>Graph: object ID or UPN of the mailbox that sends (e.g. notificaciones@partner.com).</summary>
    public string SenderUserId { get; set; } = "";

    public string GraphBaseUrl { get; set; } = "https://graph.microsoft.com/v1.0/";
    public bool SaveToSentItems { get; set; }

    /// <summary>Whether <paramref name="address"/> may receive email under <see cref="RecipientAllowlist"/> (always, when it is empty).</summary>
    public bool Allows(string address)
    {
        var list = RecipientAllowlist.Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => a.Trim()).ToList();
        if (list.Count == 0)
        {
            return true;
        }
        var value = address.Trim();
        return list.Any(a => a.StartsWith('@')
            ? value.EndsWith(a, StringComparison.OrdinalIgnoreCase)
            : string.Equals(a, value, StringComparison.OrdinalIgnoreCase));
    }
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
