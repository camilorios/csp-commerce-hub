using System.Globalization;
using System.Text.RegularExpressions;
using CspCommerce.Api.Domain;

namespace CspCommerce.Api.LicenseInsight;

/// <summary>A service plan of a SKU (<c>subscribedSkus.servicePlans</c>).</summary>
public sealed record GraphServicePlan(Guid Id, string Name, string? AppliesTo);

/// <summary>A license of the tenant as <c>subscribedSkus</c> returns it (only the fields the insight uses).</summary>
public sealed record GraphSubscribedSku(
    Guid SkuId, string SkuPartNumber, string? AppliesTo, string? CapabilityStatus, int PrepaidEnabled, int PrepaidSuspended, int PrepaidWarning,
    int ConsumedUnits, IReadOnlyList<GraphServicePlan> ServicePlans);

/// <summary>A license assigned to a user, with the service plans the administrator disabled.</summary>
public sealed record GraphAssignedLicense(Guid SkuId, IReadOnlyList<Guid> DisabledPlans);

/// <summary>A user as <c>/users?$select=…</c> returns it.</summary>
public sealed record GraphLicenseUser(
    string UserPrincipalName, string? DisplayName, string? Department, string? JobTitle, string? City, string? Country, string? CompanyName,
    bool AccountEnabled, string? UserType, IReadOnlyList<GraphAssignedLicense> AssignedLicenses);

/// <summary>A row of a usage report CSV: column name (case-insensitive) → value.</summary>
public sealed class UsageReportRow(IReadOnlyDictionary<string, string> values)
{
    public string? this[string column] => values.TryGetValue(column, out var v) ? v : null;
}

/// <summary>Everything a run reads from Microsoft Graph for one tenant.</summary>
public sealed record LicenseInsightInput(
    string Period,
    IReadOnlyList<GraphSubscribedSku> Skus,
    IReadOnlyList<GraphLicenseUser> Users,
    IReadOnlyList<UsageReportRow> AppRows,
    IReadOnlyList<UsageReportRow> EmailRows,
    IReadOnlyList<UsageReportRow> TeamsRows,
    IReadOnlyList<UsageReportRow> ActiveRows,
    IReadOnlyList<UsageReportRow>? CopilotRows,
    bool IncludeDisabled = false,
    DateOnly? Today = null);

/// <summary>One user crossed with the reports (script «Detalle usuarios»).</summary>
public sealed record LicenseInsightUserRecord(
    string UserPrincipalName, string? DisplayName, string Department, string? JobTitle, string? City, string? Country, string? CompanyName,
    bool AccountEnabled, IReadOnlyList<string> Licenses, IReadOnlyList<string> IncludedKeys, IReadOnlyList<string> UnusedKeys,
    IReadOnlyList<string> IncludedWithoutUsageDataKeys, int MeasurableTools, int ToolsUsed, double AdoptionPercent, LicenseInsightSegment Segment,
    IReadOnlyDictionary<string, bool> Used, bool Word, bool Excel, bool PowerPoint, bool Outlook, bool OneNote, bool UsesWindows, bool UsesMac,
    bool UsesWeb, bool UsesMobile, int EmailsSent, int EmailsReceived, int EmailsRead, int TeamChatMessages, int PrivateChatMessages, int TeamsCalls,
    int TeamsMeetings, DateOnly? LastActivityDate)
{
    public bool Licensed => Licenses.Count > 0;
}

/// <summary>Inventory and adoption of one SKU (script «Licencias»).</summary>
public sealed record LicenseInsightLicenseRecord(
    Guid SkuId, string SkuPartNumber, string DisplayName, string? CapabilityStatus, int? Purchased, bool Unlimited, int Assigned, int? Available,
    int Warning, int Suspended, int AssignedToDisabled, int UsersAnalyzed, int? ActiveUsers, int? InactiveUsers, double? ActivePercent,
    double? AverageAdoption, IReadOnlyList<string> IncludedTools);

public sealed record LicenseInsightResult(
    DateOnly? ReportRefreshDate,
    bool NamesConcealed,
    bool CopilotAvailable,
    IReadOnlyList<LicenseInsightUserRecord> Users,
    int UsersLicensed,
    int LicensedWithoutMeasurableTools,
    IReadOnlyList<LicenseInsightToolSummary> Tools,
    IReadOnlyList<LicenseInsightPlatformSummary> Platforms,
    IReadOnlyList<LicenseInsightSegmentSummary> Segments,
    IReadOnlyList<LicenseInsightDepartmentSummary> Departments,
    IReadOnlyList<LicenseInsightLicenseRecord> Licenses);

/// <summary>A tool of the catalog: the service plans (regex over the plan name) that include it.</summary>
/// <param name="Measurable">Microsoft 365 usage reports carry usage data for it.</param>
public sealed record LicenseInsightTool(string Key, string Label, bool Measurable, Regex Plans);

/// <summary>
/// LICENSE-INSIGHT-01: faithful C# port of the logic of <c>Reporte-Adopcion-M365.ps1</c> (lines 1-700): tool catalog
/// ($ToolCatalog), included tools per user (Get-IncludedToolKeys: enabled plans that apply to users), the cross per user,
/// usage per tool, the Inactive/Low/Medium/High segments (thresholds 40 and 80), the summaries per tool, platform, segment
/// and department, and the license inventory (unlimited when 10000 or more). PowerShell comparisons are case-insensitive
/// and <c>[math]::Round</c> rounds half to even; both are kept. Pure: no I/O.
/// </summary>
public static class LicenseInsightCalculator
{
    public const string NoDepartment = "(Sin departamento)";
    public const int UnlimitedThreshold = 10000;
    public const double LowThreshold = 40;
    public const double HighThreshold = 80;

    public static readonly string[] Periods = ["D7", "D30", "D90", "D180"];

    private const RegexOptions Rx = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string OfficeRx = "^(OFFICESUBSCRIPTION|OFFICE_BUSINESS|SHAREPOINTWAC.*)$";

    /// <summary>Script <c>$ToolCatalog</c>, in its order. Copilot is measurable only when its (beta) report was read.</summary>
    public static IReadOnlyList<LicenseInsightTool> Catalog(bool copilotAvailable) =>
    [
        new("Word", "Word", true, new Regex(OfficeRx, Rx)),
        new("Excel", "Excel", true, new Regex(OfficeRx, Rx)),
        new("PowerPoint", "PowerPoint", true, new Regex(OfficeRx, Rx)),
        new("OneNote", "OneNote", true, new Regex(OfficeRx, Rx)),
        new("Correo", "Outlook / Correo", true, new Regex("^EXCHANGE_S_(STANDARD|ENTERPRISE|DESKLESS)", Rx)),
        new("Teams", "Teams", true, new Regex("^TEAMS1$", Rx)),
        new("OneDrive", "OneDrive", true, new Regex("^(ONEDRIVE.*|SHAREPOINT(STANDARD|ENTERPRISE|DESKLESS))$", Rx)),
        new("SharePoint", "SharePoint", true, new Regex("^SHAREPOINT(STANDARD|ENTERPRISE|DESKLESS)$", Rx)),
        new("Copilot", "Microsoft 365 Copilot", copilotAvailable, new Regex("^M365_COPILOT", Rx)),
        new("Planner", "Planner", false, new Regex("^PROJECTWORKMANAGEMENT", Rx)),
        new("Forms", "Forms", false, new Regex("^FORMS_PLAN", Rx)),
        new("ToDo", "To Do", false, new Regex("^BPOS_S_TODO", Rx)),
        new("Bookings", "Bookings", false, new Regex("^MICROSOFTBOOKINGS$", Rx)),
        new("Stream", "Stream", false, new Regex("^STREAM_", Rx)),
        new("Loop", "Loop", false, new Regex("^(MICROSOFT_LOOP|LOOP)", Rx)),
        new("Clipchamp", "Clipchamp", false, new Regex("^CLIPCHAMP", Rx)),
        new("Whiteboard", "Whiteboard", false, new Regex("^WHITEBOARD_", Rx)),
        new("VivaEngage", "Viva Engage", false, new Regex("^YAMMER", Rx)),
        new("PowerAutomate", "Power Automate", false, new Regex("^FLOW_", Rx)),
        new("PowerApps", "Power Apps", false, new Regex("^POWERAPPS_", Rx)),
        new("PowerBI", "Power BI", false, new Regex("^BI_AZURE", Rx)),
        new("Visio", "Visio", false, new Regex("^VISIO", Rx)),
        new("Project", "Project", false, new Regex("^PROJECT_(PROFESSIONAL|ESSENTIALS|CLIENT_SUBSCRIPTION|P1)$", Rx)),
    ];

    /// <summary>The script's basic list of commercial names (the official CSV download is not used by the Hub).</summary>
    public static readonly IReadOnlyDictionary<string, string> FriendlyNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["O365_BUSINESS_ESSENTIALS"] = "Microsoft 365 Business Basic",
        ["O365_BUSINESS_PREMIUM"] = "Microsoft 365 Business Standard",
        ["O365_BUSINESS"] = "Microsoft 365 Apps for business",
        ["SPB"] = "Microsoft 365 Business Premium",
        ["SMB_BUSINESS_PREMIUM"] = "Microsoft 365 Business Premium",
        ["STANDARDPACK"] = "Office 365 E1",
        ["ENTERPRISEPACK"] = "Office 365 E3",
        ["ENTERPRISEPREMIUM"] = "Office 365 E5",
        ["SPE_E3"] = "Microsoft 365 E3",
        ["SPE_E5"] = "Microsoft 365 E5",
        ["SPE_F1"] = "Microsoft 365 F3",
        ["DESKLESSPACK"] = "Office 365 F3",
        ["OFFICESUBSCRIPTION"] = "Microsoft 365 Apps for enterprise",
        ["EXCHANGESTANDARD"] = "Exchange Online (Plan 1)",
        ["EXCHANGEENTERPRISE"] = "Exchange Online (Plan 2)",
        ["EXCHANGEDESKLESS"] = "Exchange Online Kiosk",
        ["Microsoft_365_Copilot"] = "Microsoft 365 Copilot",
        ["POWER_BI_PRO"] = "Power BI Pro",
        ["POWER_BI_STANDARD"] = "Power BI (gratuita)",
        ["FLOW_FREE"] = "Power Automate (gratuita)",
        ["TEAMS_EXPLORATORY"] = "Teams Exploratory",
        ["EMS"] = "Enterprise Mobility + Security E3",
        ["EMSPREMIUM"] = "Enterprise Mobility + Security E5",
        ["INTUNE_A"] = "Microsoft Intune Plan 1",
        ["AAD_PREMIUM"] = "Microsoft Entra ID P1",
        ["AAD_PREMIUM_P2"] = "Microsoft Entra ID P2",
        ["VISIOCLIENT"] = "Visio Plan 2",
        ["PROJECTPROFESSIONAL"] = "Project Plan 3",
    };

    public static string SkuName(string part) => FriendlyNames.TryGetValue(part, out var name) ? name : part;

    /// <summary>Days of a period ("D30" → 30).</summary>
    public static int Days(string period) => int.Parse(period.AsSpan(1), CultureInfo.InvariantCulture);

    /// <summary>Script Get-Pct: percent with one decimal (half to even), 0 when the total is 0.</summary>
    public static double Pct(double part, double total) => total > 0 ? Math.Round(100 * part / total, 1) : 0;

    /// <summary>
    /// Script Test-UpnVisible: the report is readable when its first non-empty UPN has an '@' (or it has none). The
    /// tenant setting "display concealed names" replaces UPNs with hashes; the Hub never changes it.
    /// </summary>
    public static bool UpnVisible(IEnumerable<UsageReportRow> rows)
    {
        var sample = rows.Select(r => r["User Principal Name"]).FirstOrDefault(u => !string.IsNullOrEmpty(u));
        return sample is null || sample.Contains('@', StringComparison.Ordinal);
    }

    /// <summary>
    /// Script Get-IncludedToolKeys: the tools whose regex matches a service plan that applies to users and that the
    /// administrator did not disable (<c>disabledPlans</c>) in any of the user's licenses.
    /// </summary>
    public static IReadOnlyList<string> IncludedToolKeys(
        GraphLicenseUser user, IReadOnlyDictionary<Guid, GraphSubscribedSku> skus, IReadOnlyList<LicenseInsightTool> catalog)
    {
        var planNames = new List<string>();
        foreach (var license in user.AssignedLicenses)
        {
            if (!skus.TryGetValue(license.SkuId, out var sku))
            {
                continue;
            }
            foreach (var plan in sku.ServicePlans)
            {
                if (string.Equals(plan.AppliesTo, "User", StringComparison.OrdinalIgnoreCase) && !license.DisabledPlans.Contains(plan.Id))
                {
                    planNames.Add(plan.Name);
                }
            }
        }
        return catalog.Where(t => planNames.Any(t.Plans.IsMatch)).Select(t => t.Key).ToList();
    }

    public static LicenseInsightSegment SegmentOf(int measurable, int used, double adoption) =>
        measurable == 0 ? LicenseInsightSegment.NoMeasurableTools
        : used == 0 ? LicenseInsightSegment.Inactive
        : adoption < LowThreshold ? LicenseInsightSegment.Low
        : adoption < HighThreshold ? LicenseInsightSegment.Medium
        : LicenseInsightSegment.High;

    public static LicenseInsightResult Calculate(LicenseInsightInput input)
    {
        var copilotAvailable = input.CopilotRows is not null;
        var catalog = Catalog(copilotAvailable);
        var measurable = catalog.Where(t => t.Measurable).ToList();

        var concealed = !UpnVisible(input.AppRows) || !UpnVisible(input.EmailRows) || !UpnVisible(input.TeamsRows) ||
                        !UpnVisible(input.ActiveRows) || (input.CopilotRows is { } cp && !UpnVisible(cp));

        var appIdx = Index(input.AppRows);
        var emailIdx = Index(input.EmailRows);
        var teamsIdx = Index(input.TeamsRows);
        var activeIdx = Index(input.ActiveRows);
        var copilotIdx = Index(input.CopilotRows ?? []);

        var refreshDate = input.AppRows.Count > 0 ? Date(input.AppRows[0]["Report Refresh Date"]) : null;
        // Script: without a refresh date in the reports, the cut-off counts from today.
        var cutoff = (refreshDate ?? input.Today)?.AddDays(-Days(input.Period));

        // Users and licenses of Entra ID: members only; disabled accounts excluded unless asked.
        var skuById = new Dictionary<Guid, GraphSubscribedSku>();
        foreach (var sku in input.Skus)
        {
            skuById[sku.SkuId] = sku;
        }
        var allMembers = input.Users.Where(u => string.Equals(u.UserType, "Member", StringComparison.OrdinalIgnoreCase)).ToList();
        var users = input.IncludeDisabled ? allMembers : allMembers.Where(u => u.AccountEnabled).ToList();

        var records = new List<LicenseInsightUserRecord>(users.Count);
        foreach (var u in users)
        {
            var key = u.UserPrincipalName.ToLowerInvariant();
            var app = appIdx.GetValueOrDefault(key);
            var em = emailIdx.GetValueOrDefault(key);
            var tm = teamsIdx.GetValueOrDefault(key);
            var act = activeIdx.GetValueOrDefault(key);

            var licenses = u.AssignedLicenses.Select(l => skuById.TryGetValue(l.SkuId, out var s) ? s.SkuPartNumber : l.SkuId.ToString()).ToList();

            var word = Yes(app, "Word");
            var excel = Yes(app, "Excel");
            var ppt = Yes(app, "PowerPoint");
            var outlook = Yes(app, "Outlook");
            var oneNote = Yes(app, "OneNote");

            var sent = Int(em, "Send Count");
            var received = Int(em, "Receive Count");
            var read = Int(em, "Read Count");
            var mailActive = sent + read > 0;

            var teamChat = Int(tm, "Team Chat Message Count");
            var privateChat = Int(tm, "Private Chat Message Count");
            var calls = Int(tm, "Call Count");
            var meetings = Int(tm, "Meeting Count");
            var teamsActive = teamChat + privateChat + calls + meetings > 0;

            DateOnly?[] dates =
            [
                Date(app?["Last Activity Date"]),
                Date(act?["Exchange Last Activity Date"]),
                Date(act?["OneDrive Last Activity Date"]),
                Date(act?["SharePoint Last Activity Date"]),
                Date(act?["Teams Last Activity Date"]),
            ];
            var lastActivity = dates.Where(d => d is not null).Max();

            var oneDriveDate = Date(act?["OneDrive Last Activity Date"]);
            var sharePointDate = Date(act?["SharePoint Last Activity Date"]);
            var copilotDate = Date(copilotIdx.GetValueOrDefault(key)?["Last Activity Date"]);

            var included = IncludedToolKeys(u, skuById, catalog);
            var used = new Dictionary<string, bool>
            {
                ["Word"] = word,
                ["Excel"] = excel,
                ["PowerPoint"] = ppt,
                ["OneNote"] = oneNote,
                ["Correo"] = mailActive || outlook,
                ["Teams"] = teamsActive,
                ["OneDrive"] = Within(oneDriveDate, cutoff),
                ["SharePoint"] = Within(sharePointDate, cutoff),
                ["Copilot"] = Within(copilotDate, cutoff),
            };
            var measurableIncluded = measurable.Where(t => included.Contains(t.Key)).Select(t => t.Key).ToList();
            var usedKeys = measurableIncluded.Where(k => used[k]).ToList();
            var unusedKeys = measurableIncluded.Where(k => !used[k]).ToList();
            var noData = included.Where(k => !measurableIncluded.Contains(k)).ToList();
            var score = usedKeys.Count;
            var adoption = measurableIncluded.Count > 0 ? Math.Round(100.0 * score / measurableIncluded.Count, 1) : 0;

            records.Add(new LicenseInsightUserRecord(
                u.UserPrincipalName, u.DisplayName, string.IsNullOrEmpty(u.Department) ? NoDepartment : u.Department, u.JobTitle, u.City, u.Country,
                u.CompanyName, u.AccountEnabled, licenses, included, unusedKeys, noData, measurableIncluded.Count, score, adoption,
                SegmentOf(measurableIncluded.Count, score, adoption), used, word, excel, ppt, outlook, oneNote,
                Yes(app, "Windows"), Yes(app, "Mac"), Yes(app, "Web"), Yes(app, "Mobile"),
                sent, received, read, teamChat, privateChat, calls, meetings, lastActivity));
        }

        // Summaries over licensed users with at least one measurable tool.
        var licensed = records.Where(r => r.Licensed && r.MeasurableTools > 0).ToList();
        var totalLicensed = licensed.Count;
        var withoutMeasurable = records.Count(r => r.Licensed && r.MeasurableTools == 0);

        var tools = measurable.Select(t =>
        {
            var inc = licensed.Where(r => r.IncludedKeys.Contains(t.Key)).ToList();
            if (concealed)
            {
                return new LicenseInsightToolSummary(t.Key, t.Label, inc.Count, null, null, null);
            }
            var n = inc.Count(r => r.Used[t.Key]);
            return new LicenseInsightToolSummary(t.Key, t.Label, inc.Count, n, inc.Count - n, Pct(n, inc.Count));
        }).ToList();

        IReadOnlyList<LicenseInsightPlatformSummary> platforms = [];
        IReadOnlyList<LicenseInsightSegmentSummary> segments = [];
        IReadOnlyList<LicenseInsightDepartmentSummary> departments = [];
        if (!concealed)
        {
            platforms =
            [
                Platform("Windows", licensed.Count(r => r.UsesWindows), totalLicensed),
                Platform("Mac", licensed.Count(r => r.UsesMac), totalLicensed),
                Platform("Web", licensed.Count(r => r.UsesWeb), totalLicensed),
                Platform("Movil", licensed.Count(r => r.UsesMobile), totalLicensed),
            ];
            segments = new[] { LicenseInsightSegment.Inactive, LicenseInsightSegment.Low, LicenseInsightSegment.Medium, LicenseInsightSegment.High }
                .Select(s =>
                {
                    var n = licensed.Count(r => r.Segment == s);
                    return new LicenseInsightSegmentSummary(s, n, Pct(n, totalLicensed));
                }).ToList();
            departments = Departments(licensed, measurable);
        }

        var inventory = input.Skus.Where(s => string.Equals(s.AppliesTo, "User", StringComparison.OrdinalIgnoreCase)).Select(sku =>
        {
            var holders = licensed.Where(r => r.Licenses.Contains(sku.SkuPartNumber, StringComparer.OrdinalIgnoreCase)).ToList();
            var hc = holders.Count;
            var disabled = allMembers.Count(u => !u.AccountEnabled && u.AssignedLicenses.Any(l => l.SkuId == sku.SkuId));
            var skuTools = catalog.Where(t => sku.ServicePlans.Any(p => t.Plans.IsMatch(p.Name))).Select(t => t.Label).ToList();
            var unlimited = sku.PrepaidEnabled >= UnlimitedThreshold;
            int? active = concealed ? null : holders.Count(r => r.Segment != LicenseInsightSegment.Inactive);
            return new LicenseInsightLicenseRecord(
                sku.SkuId, sku.SkuPartNumber, SkuName(sku.SkuPartNumber), sku.CapabilityStatus,
                unlimited ? null : sku.PrepaidEnabled, unlimited, sku.ConsumedUnits,
                unlimited ? null : Math.Max(sku.PrepaidEnabled - sku.ConsumedUnits, 0),
                sku.PrepaidWarning, sku.PrepaidSuspended, disabled, hc,
                active, hc - active, active is { } a ? Pct(a, hc) : null,
                concealed ? null : hc > 0 ? Math.Round(holders.Average(r => r.AdoptionPercent), 1) : 0,
                skuTools);
        }).OrderByDescending(l => l.Assigned).ToList();

        return new LicenseInsightResult(refreshDate, concealed, copilotAvailable, records, totalLicensed, withoutMeasurable, tools, platforms,
            segments, departments, inventory);
    }

    /// <summary>Labels of tool keys, in the given order (script «HerramientasIncluidas», «NoUtiliza»…).</summary>
    public static string Labels(IEnumerable<string> keys, bool copilotAvailable)
    {
        var labels = Catalog(copilotAvailable).ToDictionary(t => t.Key, t => t.Label);
        return string.Join(", ", keys.Select(k => labels.GetValueOrDefault(k, k)));
    }

    private static LicenseInsightPlatformSummary Platform(string name, int n, int total) => new(name, n, Pct(n, total));

    /// <summary>Script «Por departamento»: Group-Object is case-insensitive (the first spelling names the group); sorted by users.</summary>
    private static List<LicenseInsightDepartmentSummary> Departments(List<LicenseInsightUserRecord> licensed, List<LicenseInsightTool> measurable) =>
        licensed.GroupBy(r => r.Department, StringComparer.OrdinalIgnoreCase).Select(g =>
        {
            var group = g.ToList();
            var c = group.Count;
            var pct = new Dictionary<string, double?>();
            foreach (var t in measurable)
            {
                var inc = group.Where(r => r.IncludedKeys.Contains(t.Key)).ToList();
                pct[t.Key] = inc.Count > 0 ? Pct(inc.Count(r => r.Used[t.Key]), inc.Count) : null;
            }
            return new LicenseInsightDepartmentSummary(
                group[0].Department, c, Math.Round(group.Average(r => r.AdoptionPercent), 1), pct,
                Pct(group.Count(r => r.Segment == LicenseInsightSegment.Inactive), c),
                Math.Round(group.Average(r => (double)r.EmailsSent), 1),
                Math.Round(group.Average(r => (double)(r.TeamChatMessages + r.PrivateChatMessages)), 1),
                Math.Round(group.Average(r => (double)r.TeamsMeetings), 1));
        }).OrderByDescending(d => d.Users).ThenBy(d => d.Department, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Script ConvertTo-Index: rows by lower-case UPN (the last row of a repeated UPN wins).</summary>
    private static Dictionary<string, UsageReportRow> Index(IEnumerable<UsageReportRow> rows)
    {
        var idx = new Dictionary<string, UsageReportRow>(StringComparer.Ordinal);
        foreach (var r in rows)
        {
            if (r["User Principal Name"] is { Length: > 0 } upn)
            {
                idx[upn.ToLowerInvariant()] = r;
            }
        }
        return idx;
    }

    private static bool Yes(UsageReportRow? row, string column) => string.Equals(row?[column], "Yes", StringComparison.OrdinalIgnoreCase);

    /// <summary>Script ConvertTo-Int: 0 when empty or not an integer.</summary>
    private static int Int(UsageReportRow? row, string column) =>
        int.TryParse(row?[column], NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;

    /// <summary>Script ConvertTo-Date: Graph reports write yyyy-MM-dd; anything unreadable is no date.</summary>
    internal static DateOnly? Date(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }
        if (DateOnly.TryParseExact(value.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
        {
            return d;
        }
        return DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt) ? DateOnly.FromDateTime(dt) : null;
    }

    /// <summary>Activity within the period: on or after the cut-off (report refresh date minus the period's days).</summary>
    private static bool Within(DateOnly? date, DateOnly? cutoff) => date is { } d && cutoff is { } c && d >= c;
}
