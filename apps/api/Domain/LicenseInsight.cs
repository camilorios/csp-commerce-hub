namespace CspCommerce.Api.Domain;

/// <summary>LICENSE-INSIGHT-01: state of one read of a customer's Microsoft 365 licenses and usage.</summary>
public enum LicenseInsightRunStatus
{
    /// <summary>Queued (scheduler or console); a worker takes it.</summary>
    Pending,

    Running,

    Succeeded,

    /// <summary>
    /// Microsoft Graph or Entra answered 401/403 (or the app has no service principal in the customer tenant): the
    /// customer's administrator has not consented to the new permissions yet. Not a generic error: the partner sends the
    /// admin consent link again.
    /// </summary>
    ConsentRequired,

    Failed,
}

public enum LicenseInsightTrigger
{
    /// <summary>The weekly scheduler.</summary>
    Scheduled,

    /// <summary>A partner relaunched it from the console.</summary>
    Manual,
}

/// <summary>Adoption segment of a user (Reporte-Adopcion-M365.ps1: thresholds 40 and 80).</summary>
public enum LicenseInsightSegment
{
    /// <summary>The user's licenses include no tool with usage data ("Sin herramientas medibles").</summary>
    NoMeasurableTools,

    /// <summary>Uses none of the measurable tools included in their licenses.</summary>
    Inactive,

    /// <summary>Uses less than 40 % of them.</summary>
    Low,

    /// <summary>From 40 % to less than 80 %.</summary>
    Medium,

    /// <summary>80 % or more.</summary>
    High,
}

/// <summary>Per tool: licensed users (with the tool in their licenses) and how many used it in the period.</summary>
/// <param name="UsersUsing">Null when it cannot be measured (names concealed in the reports).</param>
public sealed record LicenseInsightToolSummary(string Key, string Label, int LicensedUsers, int? UsersUsing, int? UsersNotUsing, double? AdoptionPercent);

public sealed record LicenseInsightPlatformSummary(string Platform, int Users, double Percent);

public sealed record LicenseInsightSegmentSummary(LicenseInsightSegment Segment, int Users, double Percent);

/// <param name="ToolPercent">Adoption per measurable tool key; null when nobody in the department has the tool.</param>
public sealed record LicenseInsightDepartmentSummary(
    string Department, int Users, double AverageAdoption, Dictionary<string, double?> ToolPercent, double InactivePercent,
    double AverageEmailsSent, double AverageTeamsMessages, double AverageTeamsMeetings);

/// <summary>
/// LICENSE-INSIGHT-01: one read of a customer tenant's licenses (subscribedSkus), users and Microsoft 365 usage reports,
/// with the summaries per tool, platform, segment and department. Organization-owned (query filter and RLS).
/// </summary>
public class LicenseInsightRun : Entity
{
    public const int ErrorMaxLength = 2000;
    public const int PeriodMaxLength = 8;
    public const int DisplayNameMaxLength = 256;

    public Guid OrganizationId { get; set; }

    public LicenseInsightRunStatus Status { get; set; } = LicenseInsightRunStatus.Pending;

    public LicenseInsightTrigger Trigger { get; set; }

    /// <summary>Report window: D7, D30, D90 or D180.</summary>
    public required string Period { get; set; }

    /// <summary>Unique per organization and ISO week for scheduled runs (one per week across replicas); null for manual ones.</summary>
    public string? ScheduleKey { get; set; }

    /// <summary>Partner user who relaunched it (manual runs).</summary>
    public Guid? RequestedBy { get; set; }

    /// <summary>Replica that is running it (claims a pending run).</summary>
    public Guid? OwnerInstanceId { get; set; }

    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }

    /// <summary>"Report Refresh Date" of the usage reports: the cut-off date of the data Microsoft returned.</summary>
    public DateOnly? ReportRefreshDate { get; set; }

    /// <summary>Organization name in Entra (<c>/organization</c>).</summary>
    public string? TenantDisplayName { get; set; }

    /// <summary>
    /// The tenant conceals user names in its reports (no '@' in the UPNs): usage cannot be matched to users, so only the
    /// aggregates per license and tool are kept, no per-user detail. The Hub never changes the tenant's report settings.
    /// </summary>
    public bool NamesConcealed { get; set; }

    /// <summary>The Copilot usage report (beta) was read; otherwise Copilot is not measurable in this run.</summary>
    public bool CopilotAvailable { get; set; }

    public int UsersAnalyzed { get; set; }
    public int UsersLicensed { get; set; }
    public int LicensedWithoutMeasurableTools { get; set; }

    public List<LicenseInsightToolSummary> ToolSummary { get; set; } = [];
    public List<LicenseInsightPlatformSummary> PlatformSummary { get; set; } = [];
    public List<LicenseInsightSegmentSummary> SegmentSummary { get; set; } = [];
    public List<LicenseInsightDepartmentSummary> DepartmentSummary { get; set; } = [];

    /// <summary>Sanitized failure (Spanish, partner-facing): HTTP status and Graph error code, never bodies or tokens.</summary>
    public string? Error { get; set; }
}

/// <summary>LICENSE-INSIGHT-01: one user of a run (Reporte-Adopcion-M365.ps1 «Detalle usuarios»). Not kept when names are concealed.</summary>
public class LicenseInsightUser
{
    public const int TextMaxLength = 256;
    public const int ListMaxLength = 2000;

    public long Id { get; set; }
    public Guid RunId { get; set; }
    public Guid OrganizationId { get; set; }

    public required string UserPrincipalName { get; set; }
    public string? DisplayName { get; set; }
    public required string Department { get; set; }
    public string? JobTitle { get; set; }
    public string? City { get; set; }
    public string? Country { get; set; }
    public string? CompanyName { get; set; }
    public bool AccountEnabled { get; set; }
    public bool Licensed { get; set; }

    /// <summary>SKU part numbers, "; "-separated (as the script).</summary>
    public string Licenses { get; set; } = "";

    /// <summary>Tool keys included in the user's licenses (enabled plans only), comma-separated.</summary>
    public string IncludedTools { get; set; } = "";

    /// <summary>Measurable included tools the user did not use in the period.</summary>
    public string UnusedTools { get; set; } = "";

    /// <summary>Included tools Microsoft reports no usage for (Planner, Forms…).</summary>
    public string IncludedWithoutUsageData { get; set; } = "";

    public int MeasurableTools { get; set; }
    public int ToolsUsed { get; set; }
    public double AdoptionPercent { get; set; }
    public LicenseInsightSegment Segment { get; set; }

    public bool Word { get; set; }
    public bool Excel { get; set; }
    public bool PowerPoint { get; set; }
    public bool Outlook { get; set; }
    public bool OneNote { get; set; }
    public bool Email { get; set; }
    public bool Teams { get; set; }
    public bool OneDrive { get; set; }
    public bool SharePoint { get; set; }
    public bool Copilot { get; set; }

    public bool UsesWindows { get; set; }
    public bool UsesMac { get; set; }
    public bool UsesWeb { get; set; }
    public bool UsesMobile { get; set; }

    public int EmailsSent { get; set; }
    public int EmailsReceived { get; set; }
    public int EmailsRead { get; set; }
    public int TeamChatMessages { get; set; }
    public int PrivateChatMessages { get; set; }
    public int TeamsCalls { get; set; }
    public int TeamsMeetings { get; set; }

    public DateOnly? LastActivityDate { get; set; }
}

/// <summary>LICENSE-INSIGHT-01: inventory and adoption of one license (SKU) of a run (script «Licencias»).</summary>
public class LicenseInsightLicense
{
    public const int TextMaxLength = 256;

    public long Id { get; set; }
    public Guid RunId { get; set; }
    public Guid OrganizationId { get; set; }

    public Guid SkuId { get; set; }
    public required string SkuPartNumber { get; set; }

    /// <summary>Commercial name (basic list of the script; the part number when unknown).</summary>
    public required string DisplayName { get; set; }

    /// <summary>capabilityStatus: Enabled, Warning, Suspended, Deleted, LockedOut.</summary>
    public string? CapabilityStatus { get; set; }

    /// <summary>prepaidUnits.enabled; null when unlimited (&gt;= 10000, free or trial licenses).</summary>
    public int? Purchased { get; set; }

    public bool Unlimited { get; set; }

    /// <summary>consumedUnits.</summary>
    public int Assigned { get; set; }

    /// <summary>max(Purchased - Assigned, 0); null when unlimited.</summary>
    public int? Available { get; set; }

    public int Warning { get; set; }
    public int Suspended { get; set; }

    /// <summary>Assigned to disabled accounts (wasted seats).</summary>
    public int AssignedToDisabled { get; set; }

    /// <summary>Licensed users analyzed that hold this license.</summary>
    public int UsersAnalyzed { get; set; }

    /// <summary>Holders with some activity (segment other than inactive); null when names are concealed.</summary>
    public int? ActiveUsers { get; set; }

    public int? InactiveUsers { get; set; }
    public double? ActivePercent { get; set; }
    public double? AverageAdoption { get; set; }

    /// <summary>Labels of the tools included in the SKU, comma-separated.</summary>
    public string IncludedTools { get; set; } = "";
}
