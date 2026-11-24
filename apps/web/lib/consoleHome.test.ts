import { describe, expect, it } from "vitest";
import { order } from "../test/fixtures";
import type { PartnerInvoice, ProfitabilityRow, ReconciliationSummary } from "./types";
import { consoleActions, latestIngested, unresolvedDifference } from "./consoleHome";

const invoice = (over: Partial<PartnerInvoice>) => ({ id: "i", invoiceNumber: "G1", ingestStatus: "Ingested", createdAt: "2026-11-01", billingPeriodStart: null, ingestedAt: "2026-11-02", ...over }) as PartnerInvoice;
const summary = (variance: number, unassigned = 0) => ({ variance, unassignedCustomers: Array.from({ length: unassigned }, () => ({})) }) as ReconciliationSummary;
const row = (over: Partial<ProfitabilityRow>) => ({ organizationId: "o", organizationName: "Contoso", statementId: "s", status: "Draft", cost: 10, revenue: 12, margin: 2, marginPercent: 16.7, unmappedLines: 0, ...over }) as ProfitabilityRow;

// CSPHUB-UI-07
describe("console home data", () => {
  it("takes the latest ingested invoice by billing period", () => {
    expect(latestIngested([
      invoice({ id: "a", billingPeriodStart: "2026-09-01" }),
      invoice({ id: "b", billingPeriodStart: "2026-10-01" }),
      invoice({ id: "c", billingPeriodStart: "2026-11-01", ingestStatus: "Failed" }),
    ])?.id).toBe("b");
    expect(latestIngested([invoice({ ingestStatus: "NotIngested" })])).toBeNull();
  });

  it("rounds the unresolved difference to cents", () => {
    expect(unresolvedDifference(summary(312.004))).toBe(312);
    expect(unresolvedDifference(summary(0))).toBe(0);
  });

  it("lists failed provisioning, approvals, differences and statements to issue, each leading to its screen", () => {
    const rows = consoleActions({
      queue: [order({ id: "q", number: "ORD-Q", status: "PendingPartnerReview" })],
      failed: [order({ id: "f", number: "ORD-F", status: "ProvisioningFailed" })],
      invoice: invoice({}),
      summary: summary(12.5),
      rows: [row({ status: "Approved", organizationName: "Fabrikam", revenue: 99 }), row({})],
    });
    expect(rows.map((r) => [r.kind, r.subject, r.href])).toEqual([
      ["provisioningFailed", "ORD-F", "/portal/admin/approvals#failed"],
      ["approval", "ORD-Q", "/portal/admin/approvals"],
      ["difference", "G1", "/portal/admin/billing"],
      ["toIssue", "Fabrikam", "/portal/admin/billing"],
    ]);
  });

  it("adds no difference row when the reconciliation is clean", () => {
    expect(consoleActions({ queue: [], failed: [], invoice: invoice({}), summary: summary(0), rows: [row({})] })).toEqual([]);
  });
});
