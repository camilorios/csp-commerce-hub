namespace CspCommerce.Api.Support;

/// <summary>Support chat, L1 cases and the ITSM connector (SUPPORT-01). Everything external is off until configured.</summary>
public sealed class SupportOptions
{
    public const string Section = "Support";

    public AssistantOptions Assistant { get; set; } = new();
    public ItsmOptions Itsm { get; set; } = new();
    public CustomerNoticeOptions CustomerNotices { get; set; } = new();
}

/// <summary>
/// Notices to the customer who opened a case when an agent answers or the case is resolved or escalated (SUPPORT-02).
/// They go through the notification outbox: with email off they only reach the log.
/// </summary>
public sealed class CustomerNoticeOptions
{
    public bool Enabled { get; set; } = true;

    /// <summary>At most one notice per case in this window, so a conversation with an agent does not flood the inbox.</summary>
    public TimeSpan MinInterval { get; set; } = TimeSpan.FromMinutes(15);
}

public enum AssistantProvider
{
    /// <summary>Claude deployed in a Microsoft Foundry resource of the partner's Azure subscription.</summary>
    Foundry,

    /// <summary>The Claude API directly, with an Anthropic API key.</summary>
    Anthropic,
}

public sealed class AssistantOptions
{
    public AssistantProvider Provider { get; set; } = AssistantProvider.Foundry;

    /// <summary>
    /// Foundry: name of the resource (the subdomain of <c>https://{name}.services.ai.azure.com</c>). Empty = no assistant.
    /// </summary>
    public string FoundryResource { get; set; } = "";

    /// <summary>
    /// Foundry (default): key of the Foundry resource; empty signs in with the API's managed identity (Entra ID), which
    /// needs the Foundry User role (formerly Azure AI User) on the resource. Only with <c>Provider=Anthropic</c> is it a
    /// Claude API key. It is a secret: set it from Key Vault or a container app secret, never in appsettings.
    /// </summary>
    public string ApiKey { get; set; } = "";

    /// <summary>Foundry: name of the model deployment. Anthropic: model ID.</summary>
    public string Model { get; set; } = "claude-opus-5-5";

    public bool IsConfigured => Provider == AssistantProvider.Foundry
        ? !string.IsNullOrWhiteSpace(FoundryResource)
        : !string.IsNullOrWhiteSpace(ApiKey);

    /// <summary>low, medium, high, xhigh or max. Medium balances accuracy and waiting time for a chat.</summary>
    public string Effort { get; set; } = "medium";

    /// <summary>
    /// Output limit per answer, thinking included. Answers are meant to fit in about 80 words; the margin covers
    /// adaptive thinking and the search results the model reads.
    /// </summary>
    public int MaxTokens { get; set; } = 2048;
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(120);

    /// <summary>
    /// Lets the assistant check current Microsoft documentation (billed per search). Supported on Foundry, including
    /// deployments hosted on Azure, with the <c>web_search_20250305</c> tool version.
    /// </summary>
    public bool WebSearch { get; set; } = true;

    /// <summary>Searches the model may run for one answer.</summary>
    public int WebSearchMaxUses { get; set; } = 2;
    public string[] WebSearchDomains { get; set; } = ["learn.microsoft.com", "microsoft.com", "azure.microsoft.com"];

    /// <summary>
    /// Sends the organization's active subscriptions (product names and quantities, no people) so answers fit what the
    /// customer owns. Off by default: turning it on shares that data with the model provider.
    /// </summary>
    public bool IncludeSubscriptions { get; set; }

    /// <summary>Most recent messages of the conversation sent to the model.</summary>
    public int HistoryLimit { get; set; } = 40;

    /// <summary>
    /// A conversation with the assistant that has been quiet this long is closed; the next message starts a new one.
    /// Conversations handed to an agent are not affected: their case decides when they end.
    /// </summary>
    public TimeSpan IdleTimeout { get; set; } = TimeSpan.FromMinutes(30);

    /// <summary>Answers of the assistant one user may get in 24 hours. 0 = no limit.</summary>
    public int DailyAnswersPerUser { get; set; } = 30;

    /// <summary>Answers of the assistant one user may get in 30 days. 0 = no limit.</summary>
    public int MonthlyAnswersPerUser { get; set; } = 300;

    /// <summary>
    /// Answers of the assistant per conversation (session), by the customer's managed-services plan on the technology of
    /// the conversation (SUPPORT-05). 0 = no session limit. The daily and monthly quotas above still apply.
    /// </summary>
    public SessionAnswerLimits SessionAnswers { get; set; } = new();
}

/// <summary>Answers per conversation by plan (SUPPORT-05, decision S3): no plan 5, Business 5, Enterprise 15, VIP no limit.</summary>
public sealed class SessionAnswerLimits
{
    public int NoPlan { get; set; } = 5;
    public int Business { get; set; } = 5;
    public int Enterprise { get; set; } = 15;

    /// <summary>0 = no session limit.</summary>
    public int VIP { get; set; }

    public bool IsValid => NoPlan >= 0 && Business >= 0 && Enterprise >= 0 && VIP >= 0;

    /// <summary>The limit for a plan; null when there is none (0 in the configuration).</summary>
    public int? For(ManagedPlanTier? tier)
    {
        var limit = tier switch
        {
            ManagedPlanTier.Business => Business,
            ManagedPlanTier.Enterprise => Enterprise,
            ManagedPlanTier.VIP => VIP,
            _ => NoPlan,
        };
        return limit > 0 ? limit : null;
    }
}

public enum ItsmProvider
{
    /// <summary>POSTs the case as JSON to any tool that accepts webhooks (Jira Service Management, Freshservice, Zendesk, …).</summary>
    Webhook,

    /// <summary>Creates an incident through the ServiceNow Table API.</summary>
    ServiceNow,
}

public sealed class ItsmOptions
{
    public bool Enabled { get; set; }
    public ItsmProvider Provider { get; set; } = ItsmProvider.Webhook;

    /// <summary>Name shown in the console, e.g. "ServiceNow" or "Jira Service Management".</summary>
    public string DisplayName { get; set; } = "";

    /// <summary>Webhook: the URL that receives the case. ServiceNow: the instance, e.g. https://acme.service-now.com.</summary>
    public string Url { get; set; } = "";

    /// <summary>Webhook: optional header that authenticates the call (e.g. Authorization). The value is a secret.</summary>
    public string AuthHeaderName { get; set; } = "";
    public string AuthHeaderValue { get; set; } = "";

    /// <summary>Webhook: when set, the body is signed as <c>X-CSPCH-Signature: sha256=&lt;hex HMAC&gt;</c>. A secret.</summary>
    public string SigningSecret { get; set; } = "";

    /// <summary>ServiceNow: basic credentials of an integration user with the <c>itil</c> role. The password is a secret.</summary>
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";

    /// <summary>ServiceNow: assignment groups for each level (name or sys_id). Empty leaves routing to ServiceNow.</summary>
    public string L2AssignmentGroup { get; set; } = "";
    public string L3AssignmentGroup { get; set; } = "";

    /// <summary>Link to a ticket when the tool does not return one; <c>{id}</c> is replaced by the ticket ID.</summary>
    public string TicketUrlTemplate { get; set; } = "";

    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

    public bool IsConfigured => Enabled && Uri.TryCreate(Url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps;
}
