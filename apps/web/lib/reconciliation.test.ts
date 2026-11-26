import { describe, expect, it } from "vitest";
import type { PartnerInvoice, ProfitabilityRow, ReconciliationLineResult, ReconciliationSummary } from "./types";
import { cycleStates, LINE_STATES, lineCounts, lineRows, quantityDelta, reconciliationKpis, reconciliationRows, rowState } from "./reconciliation";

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

// DIFF-LINE-01
describe("reconciliation per line", () => {
  const line = (over: Partial<ReconciliationLineResult>) => ({
    id: 1, organizationId: "o", customerName: "Contoso", productName: "Microsoft 365 Business Basic", subscriptionId: "SUB-1", chargeType: "new",
    chargeStartDate: null, chargeEndDate: null, microsoftQuantity: 10, customerQuantity: 10, microsoftCostUsd: 60, billedUsd: 72, differenceUsd: 0,
    status: "Match", pricingBasis: "catalog", ...over }) as ReconciliationLineResult;
  const perLine = summary({
    lines: 4, unresolvedLines: 2, unresolvedDifferenceUsd: 36,
    statusCounts: { match: 1, quantityDiff: 1, noSubscription: 1, noPrice: 0, adjustment: 1 },
    lineResults: [
      line({ id: 2, status: "NoSubscription", customerQuantity: null, billedUsd: null, microsoftCostUsd: 24, differenceUsd: 24, customerName: null }),
      line({ id: 3, status: "QuantityDiff", microsoftQuantity: 12, microsoftCostUsd: 72, differenceUsd: 12.004 }),
      line({ id: 1 }),
      line({ id: 4, status: "Adjustment", chargeType: "addQuantity", microsoftQuantity: 2, microsoftCostUsd: 6 }),
    ],
  });

  it("maps every API status to one console state and keeps the sign of the difference", () => {
    expect(Object.values(LINE_STATES)).toEqual(["match", "quantityDiff", "noSubscription", "noPrice", "adjustment"]);
    const rows = lineRows(perLine);
    expect(rows.map((r) => [r.key, r.customer, r.state, r.customerQuantity, r.billed, r.difference])).toEqual([
      ["2", "—", "noSubscription", null, null, 24], ["3", "Contoso", "quantityDiff", 10, 72, 12], ["1", "Contoso", "match", 10, 72, 0], ["4", "Contoso", "adjustment", 10, 72, 0],
    ]);
    expect(quantityDelta(rows[1])).toBe(2);
    expect(quantityDelta({ microsoftQuantity: 8, customerQuantity: 10 })).toBe(-2);
    expect(quantityDelta(rows[0])).toBeNull();
  });

  it("counts every line by state, adding up to the total", () => {
    const counts = lineCounts(perLine);
    expect(counts).toEqual({ match: 1, quantityDiff: 1, noSubscription: 1, noPrice: 0, adjustment: 1 });
    expect(Object.values(counts).reduce((a, b) => a + b, 0)).toBe(perLine.lines);
    expect(lineRows(summary())).toEqual([]);
    expect(lineCounts(summary())).toEqual({ match: 0, quantityDiff: 0, noSubscription: 0, noPrice: 0, adjustment: 0 });
  });

  it("counts as reconciled every line without an unresolved difference", () => {
    expect(reconciliationKpis(perLine, [row({})]).matchedLines).toBe(2);
  });
});
