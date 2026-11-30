import type { LicenseInsightOverview, LicenseInsightReport, LicenseInsightRun, LicenseInsightUser, LicenseInsightUserPage } from "../lib/types";
import { ORG } from "./fixtures";

/** LICENSE-INSIGHT-01: a successful run of a sample tenant (same numbers as the API's fixture). */
export function run(overrides: Partial<LicenseInsightRun> = {}): LicenseInsightRun {
  return {
    id: "run-1", organizationId: ORG, status: "Succeeded", trigger: "Scheduled", period: "D30", requestedAt: "2026-11-30T11:00:00Z",
    requestedBy: null, startedAt: "2026-11-30T11:00:05Z", completedAt: "2026-11-30T11:02:00Z", reportRefreshDate: "2026-11-28",
    tenantDisplayName: "Contoso Ltda.", namesConcealed: false, copilotAvailable: false, usersAnalyzed: 6, usersLicensed: 4,
    licensedWithoutMeasurableTools: 1, error: null, ...overrides,
  };
}

export function report(overrides: Partial<LicenseInsightRun> = {}): LicenseInsightReport {
  const r = run(overrides);
  const concealed = r.namesConcealed;
  return {
    run: r,
    tools: [
      { key: "Word", label: "Word", licensedUsers: 3, usersUsing: concealed ? null : 2, usersNotUsing: concealed ? null : 1, adoptionPercent: concealed ? null : 66.7 },
      { key: "Teams", label: "Teams", licensedUsers: 3, usersUsing: concealed ? null : 1, usersNotUsing: concealed ? null : 2, adoptionPercent: concealed ? null : 33.3 },
    ],
    platforms: concealed ? [] : [{ platform: "Windows", users: 2, percent: 50 }],
    segments: concealed ? [] : [
      { segment: "Inactive", users: 1, percent: 25 }, { segment: "Low", users: 1, percent: 25 },
      { segment: "Medium", users: 1, percent: 25 }, { segment: "High", users: 1, percent: 25 },
    ],
    departments: concealed ? [] : [
      { department: "Ventas", users: 2, averageAdoption: 50, toolPercent: {}, inactivePercent: 50, averageEmailsSent: 1, averageTeamsMessages: 1, averageTeamsMeetings: 0 },
      { department: "IT", users: 2, averageAdoption: 40, toolPercent: {}, inactivePercent: 0, averageEmailsSent: 1, averageTeamsMessages: 1, averageTeamsMeetings: 0 },
    ],
    licenses: [
      {
        skuId: "s1", skuPartNumber: "SPB", displayName: "Microsoft 365 Business Premium", capabilityStatus: "Enabled", purchased: 10, unlimited: false,
        assigned: 4, available: 6, warning: 0, suspended: 0, assignedToDisabled: 1, usersAnalyzed: 3, activeUsers: concealed ? null : 2,
        inactiveUsers: concealed ? null : 1, activePercent: concealed ? null : 66.7, averageAdoption: concealed ? null : 55.5, includedTools: "Word, Teams",
      },
      {
        skuId: "s2", skuPartNumber: "FLOW_FREE", displayName: "Power Automate Free", capabilityStatus: "Enabled", purchased: null, unlimited: true,
        assigned: 2, available: null, warning: 0, suspended: 0, assignedToDisabled: 0, usersAnalyzed: 2, activeUsers: null, inactiveUsers: null,
        activePercent: null, averageAdoption: null, includedTools: "Power Automate",
      },
    ],
  };
}

export function overview(overrides: Partial<LicenseInsightRun> = {}, latest?: Partial<LicenseInsightRun>): LicenseInsightOverview {
  const rep = report(overrides);
  return { organizationId: ORG, latestRun: latest ? run({ ...overrides, ...latest }) : rep.run, report: rep };
}

export function user(overrides: Partial<LicenseInsightUser> = {}): LicenseInsightUser {
  return {
    userPrincipalName: "ana@contoso.com", displayName: "Ana Pérez", department: "Ventas", jobTitle: "Gerente", city: null, country: null, companyName: null,
    accountEnabled: true, licenses: [{ skuPartNumber: "SPB", displayName: "Microsoft 365 Business Premium" }], includedTools: ["Word", "Teams"],
    unusedTools: ["Teams"], includedWithoutUsageData: [], measurableTools: 2, toolsUsed: 1, adoptionPercent: 50, segment: "Medium",
    word: true, excel: false, powerPoint: false, outlook: false, oneNote: false, email: false, teams: false, oneDrive: false, sharePoint: false, copilot: false,
    usesWindows: true, usesMac: false, usesWeb: false, usesMobile: false, emailsSent: 0, emailsReceived: 0, emailsRead: 0, teamChatMessages: 0,
    privateChatMessages: 0, teamsCalls: 0, teamsMeetings: 0, lastActivityDate: "2026-11-27", ...overrides,
  };
}

export function page(items: LicenseInsightUser[], totalCount = items.length, pageNumber = 1): LicenseInsightUserPage {
  return { items, page: pageNumber, pageSize: 25, totalCount, runId: "run-1", reportRefreshDate: "2026-11-28", namesConcealed: false };
}
