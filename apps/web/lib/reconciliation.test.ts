import { describe, expect, it } from "vitest";
import type { PartnerInvoice, ProfitabilityRow, ReconciliationSummary } from "./types";
import { cycleStates, reconciliationKpis, reconciliationRows, rowState } from "./reconciliation";

const summary = (over: Partial<ReconciliationSummary> = {}) => ({ lines: 128, subtotal: 100, tax: 0, total: 15420.55, statementsCost: 0, variance: 312, byChargeType: [],
  unassignedCustomers: [{ customerTenantId: "t-1", customerName: "Tailspin Toys", lines: 3, subtotal: 312 }], ...over }) as ReconciliationSummary;
const row = (over: Partial<ProfitabilityRow>) => ({ organizationId: "o", organizationName: "Contoso", statementId: "s", status: "Draft", cost: 100, revenue: 120, margin: 20, marginPercent: 16.7, unmappedLines: 0, ...over }) as ProfitabilityRow;
const ingested = { ingestStatus: "Ingested" } as PartnerInvoice;

// CSPHUB-UI-09
describe("reconciliation results", () => {
  it("derives one state per customer and signs the difference as cost − billed", () => {
    expect(rowState(row({}))).toBe("match");
    expect(rowState(row({ unmappedLines: 2 }))).toBe("noSubscription");
    expect(rowState(row({ revenue: 0 }))).toBe("noPrice");
    expect(rowState(row({ cost: 0, revenue: 15 }))).toBe("adjustment");
    const rows = reconciliationRows(summary(), [row({}), row({ organizationId: "n", organizationName: "Northwind", cost: 980.5, revenue: 940 })]);
    expect(rows.map((r) => [r.customer, r.state, r.difference])).toEqual([
      ["Contoso", "match", -20], ["Northwind", "match", 40.5], ["Tailspin Toys", "noSubscription", 312],
    ]);
  });

  it("computes cost, billed, margin, matched lines and the unresolved difference", () => {
    const kpis = reconciliationKpis(summary(), [row({ unmappedLines: 2 }), row({ cost: 50, revenue: 40 })]);
    expect(kpis).toEqual({ cost: 15420.55, billed: 160, margin: 10, marginPercent: 6.3, matchedLines: 123, totalLines: 128, unresolved: 312 });
  });

  it("places the invoice in the cycle and never skips an unfinished step", () => {
    expect(cycleStates(null, null, null)).toEqual({ import: "current", reconcile: "pending", review: "pending", approve: "pending", issue: "pending" });
    expect(cycleStates(ingested, summary(), [row({ statementId: null })]).reconcile).toBe("current");
    expect(cycleStates(ingested, summary(), [row({})]).review).toBe("current");
    expect(cycleStates(ingested, summary({ variance: 0 }), [row({})]).approve).toBe("current");
    expect(cycleStates(ingested, summary({ variance: 0 }), [row({ status: "Approved" })]).issue).toBe("current");
    expect(cycleStates(ingested, summary({ variance: 0 }), [row({ status: "Issued" })]).issue).toBe("done");
    // A difference blocks the review even if the statements were already approved.
    expect(cycleStates(ingested, summary(), [row({ status: "Approved" })])).toMatchObject({ review: "current", approve: "pending" });
  });
});
