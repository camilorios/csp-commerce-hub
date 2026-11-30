import { describe, expect, it } from "vitest";
import { customerAdmin, customerUser, finance, operator } from "../test/fixtures";
import { report } from "../test/licenseInsight";
import { canRelaunchLicenseInsight, canSeeLicenseInsightConsole, canSeeLicenseUsage, exportFileName, notice, totals, unusedSeats } from "./licenseInsight";
import { customerNavigation, partnerNavigation } from "./navigation";
import type { Me } from "./types";

const on = (me: Me): Me => ({ ...me, features: { licenseInsight: true } });

describe("license insight rules (LICENSE-INSIGHT-01 phase 2)", () => {
  it("«Uso de licencias» only for the customer's Global Administrator (CustomerAdmin of a customer tenant) with the feature on", () => {
    expect(canSeeLicenseUsage(on(customerAdmin))).toBe(true);
    expect(canSeeLicenseUsage(customerAdmin)).toBe(false);
    expect(canSeeLicenseUsage(on(customerUser))).toBe(false);
    expect(canSeeLicenseUsage(on({ ...customerAdmin, access: { granted: false, reason: "NotGlobalAdmin", message: "" } }))).toBe(false);
    // Partner staff with a membership never get the customer section (the API refuses the home tenant).
    expect(canSeeLicenseUsage(on({ ...customerAdmin, isHomeTenant: true }))).toBe(false);
    expect(customerNavigation(on(customerAdmin)).map((i) => i.href)).toContain("/portal/license-usage");
    expect(customerNavigation(customerAdmin).map((i) => i.href)).not.toContain("/portal/license-usage");
    expect(customerNavigation(on(customerUser)).map((i) => i.href)).not.toContain("/portal/license-usage");
  });

  it("every partner role sees the console view; only ManageOrganizations relaunches", () => {
    expect([canSeeLicenseInsightConsole(on(finance)), canRelaunchLicenseInsight(on(finance))]).toEqual([true, false]);
    expect([canSeeLicenseInsightConsole(on(operator)), canRelaunchLicenseInsight(on(operator))]).toEqual([true, true]);
    expect(canSeeLicenseInsightConsole(finance)).toBe(false);
    expect(partnerNavigation(on(finance)).map((i) => i.href)).toEqual(["/portal/admin", "/portal/admin/renewals", "/portal/admin/license-insight", "/portal/admin/billing"]);
    expect(partnerNavigation(finance).map((i) => i.href)).not.toContain("/portal/admin/license-insight");
  });

  it("totals: assigned, active and inactive users, weighted adoption and unused seats (paid licenses only)", () => {
    expect(totals(report())).toEqual({
      assigned: 6, purchased: 10, activeUsers: 3, inactiveUsers: 1, adoption: 45, available: 6, assignedToInactive: 1, assignedToDisabled: 1,
    });
    const concealed = totals(report({ namesConcealed: true }));
    expect([concealed.activeUsers, concealed.inactiveUsers, concealed.adoption, concealed.assignedToInactive]).toEqual([null, null, null, null]);
    expect(unusedSeats(report().licenses[0])).toBe(8);
    expect(unusedSeats(report().licenses[1])).toBeNull();
  });

  it("notice from the latest run, and the export's file name", () => {
    const base = { organizationId: "o", report: null };
    expect(notice({ ...base, latestRun: null })).toBe("notYet");
    expect(notice({ ...base, latestRun: { ...report().run, status: "Running" } })).toBe("inProgress");
    expect(notice({ ...base, latestRun: { ...report().run, status: "ConsentRequired" } })).toBe("consentRequired");
    expect(notice({ ...base, latestRun: { ...report().run, status: "Failed" } })).toBe("failed");
    expect(notice({ ...base, latestRun: report().run })).toBe("none");
    expect(exportFileName(report())).toBe("uso-de-licencias-2026-11-28.xlsx");
  });
});
