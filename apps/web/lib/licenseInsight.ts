import { isPartnerManager } from "./permissions";
import type { LicenseInsightLicense, LicenseInsightOverview, LicenseInsightReport, LicenseInsightSegment, Me } from "./types";

/** «Uso de licencias» in the self-service portal (LICENSE-INSIGHT-01, phase 2). */
export const LICENSE_USAGE_PATH = "/portal/license-usage";
/** The same report per customer in the partner console. */
export const LICENSE_INSIGHT_CONSOLE_PATH = "/portal/admin/license-insight";

/** The four segments of the script (and of the API), in their order; "NoMeasurableTools" is counted apart. */
export const SEGMENTS: LicenseInsightSegment[] = ["Inactive", "Low", "Medium", "High"];

/** Key of the Copilot tool in the API's catalog. */
export const COPILOT_KEY = "Copilot";

export function licenseInsightEnabled(me: Me): boolean {
  return me.features?.licenseInsight === true;
}

/**
 * The customer section is only for the Global Administrator of the customer's own tenant. ACCESS-AUTO-01 only lets
 * Global Administrators into a customer tenant, as CustomerAdmin of their organization; the API checks the `wids` claim
 * again on every request (policy CustomerGlobalAdmin).
 */
export function canSeeLicenseUsage(me: Me, organizationId?: string | null): boolean {
  if (!licenseInsightEnabled(me) || me.isHomeTenant || me.access?.granted === false) return false;
  const orgs = organizationId ? me.organizations.filter((o) => o.id === organizationId) : me.organizations;
  return orgs.some((o) => o.role === "CustomerAdmin");
}

/** Every partner role sees the console view (PartnerStaff); FinanceAnalyst sees it too, but does not relaunch. */
export function canSeeLicenseInsightConsole(me: Me): boolean {
  return licenseInsightEnabled(me) && me.isPartnerStaff;
}

/** «Relanzar»: ManageOrganizations (PlatformAdmin and PartnerOperator), as the API. */
export function canRelaunchLicenseInsight(me: Me): boolean {
  return licenseInsightEnabled(me) && isPartnerManager(me);
}

export interface LicenseInsightTotals {
  /** Seats assigned across every license (consumedUnits). */
  assigned: number;
  /** Seats bought across the paid (limited) licenses; null when every license is unlimited. */
  purchased: number | null;
  /** Licensed users with at least one measurable tool used (segments Low, Medium, High); null with concealed names. */
  activeUsers: number | null;
  /** Segment Inactive; null with concealed names. */
  inactiveUsers: number | null;
  /** Mean adoption of the licensed users (weighted by department size); null when it cannot be measured. */
  adoption: number | null;
  /** Paid seats bought and not assigned. */
  available: number;
  /** Seats held by users without activity in the period; null with concealed names. */
  assignedToInactive: number | null;
  /** Seats assigned to disabled accounts. */
  assignedToDisabled: number;
}

const sum = (values: number[]) => values.reduce((a, b) => a + b, 0);
const round1 = (value: number) => Math.round(value * 10) / 10;

export function totals(report: LicenseInsightReport): LicenseInsightTotals {
  const concealed = report.run.namesConcealed;
  const paid = report.licenses.filter((l) => !l.unlimited);
  const count = (s: LicenseInsightSegment) => report.segments.find((x) => x.segment === s)?.users ?? 0;
  const departmentUsers = sum(report.departments.map((d) => d.users));
  return {
    assigned: sum(report.licenses.map((l) => l.assigned)),
    purchased: paid.length > 0 ? sum(paid.map((l) => l.purchased ?? 0)) : null,
    activeUsers: concealed ? null : count("Low") + count("Medium") + count("High"),
    inactiveUsers: concealed ? null : count("Inactive"),
    adoption: concealed || departmentUsers === 0 ? null : round1(sum(report.departments.map((d) => d.averageAdoption * d.users)) / departmentUsers),
    available: sum(paid.map((l) => l.available ?? 0)),
    assignedToInactive: concealed ? null : sum(paid.map((l) => l.inactiveUsers ?? 0)),
    assignedToDisabled: sum(paid.map((l) => l.assignedToDisabled)),
  };
}

/** Seats of a license that are not used: bought and not assigned, held by inactive users, or on disabled accounts. */
export function unusedSeats(l: LicenseInsightLicense): number | null {
  if (l.unlimited) return null;
  return (l.available ?? 0) + (l.inactiveUsers ?? 0) + l.assignedToDisabled;
}

/** What the view shows above the report, from the latest run (any state) and the last successful report. */
export type LicenseInsightNotice = "none" | "notYet" | "inProgress" | "consentRequired" | "failed";

export function notice(overview: LicenseInsightOverview): LicenseInsightNotice {
  const status = overview.latestRun?.status;
  if (!status) return "notYet";
  if (status === "Pending" || status === "Running") return "inProgress";
  if (status === "ConsentRequired") return "consentRequired";
  if (status === "Failed") return "failed";
  return "none";
}

/** "uso-de-licencias-2026-11-28.xlsx", the name the API sends. */
export function exportFileName(report: LicenseInsightReport | null | undefined): string {
  const date = report?.run.reportRefreshDate ?? (report?.run.completedAt ?? new Date().toISOString()).slice(0, 10);
  return `uso-de-licencias-${date.replace(/[^0-9-]/g, "")}.xlsx`;
}
