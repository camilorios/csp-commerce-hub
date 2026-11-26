import type { ReconciliationState } from "../components/ui/StatusBadge";
import { stepStates, type StepState } from "../components/ui/Stepper";
import { unresolvedDifference } from "./consoleHome";
import type { PartnerInvoice, ProfitabilityRow, ReconciliationLineResult, ReconciliationSummary, StatementStatus } from "./types";

/**
 * CSPHUB-UI-09: the reconciliation results the console shows, built from the existing endpoints (reconciliation summary
 * and profitability per customer). The API has no per-line match result, so each row is a customer of the invoice and
 * its state is derived from what the API returns; "Diferencia de cantidad" needs per-line data and is never derived.
 */
export interface ReconciliationRow {
  key: string;
  customer: string;
  state: ReconciliationState;
  /** Microsoft cost. */
  cost: number;
  /** Billed to the customer (statement revenue). */
  billed: number;
  /** Microsoft cost − billed to the customer: positive means the partner loses margin. */
  difference: number;
  marginPercent: number | null;
  unmappedLines: number;
  statementId: string | null;
  statementStatus: StatementStatus | null;
}

const cents = (n: number) => Math.round(n * 100) / 100;

export function rowState(r: Pick<ProfitabilityRow, "unmappedLines" | "cost" | "revenue">): ReconciliationState {
  if (r.unmappedLines > 0) return "noSubscription";
  if (r.cost > 0 && r.revenue === 0) return "noPrice";
  if (r.cost === 0 && r.revenue !== 0) return "adjustment";
  return "match";
}

export function reconciliationRows(summary: ReconciliationSummary, rows: ProfitabilityRow[]): ReconciliationRow[] {
  const out: ReconciliationRow[] = rows.map((r) => ({
    key: r.organizationId, customer: r.organizationName, state: rowState(r), cost: r.cost, billed: r.revenue, difference: cents(r.cost - r.revenue),
    marginPercent: r.marginPercent ?? null, unmappedLines: r.unmappedLines, statementId: r.statementId ?? null, statementStatus: r.status ?? null,
  }));
  // Customers of the invoice without an organization in the portal: their cost has no subscription to bill.
  for (const u of summary.unassignedCustomers) {
    out.push({ key: `u-${u.customerTenantId}`, customer: u.customerName ?? u.customerTenantId, state: "noSubscription", cost: u.subtotal, billed: 0, difference: cents(u.subtotal),
      marginPercent: null, unmappedLines: 0, statementId: null, statementStatus: null });
  }
  return out;
}

/** DIFF-LINE-01: the API's per-line status → the console's reconciliation state (one StatusBadge map). */
export const LINE_STATES: Record<ReconciliationLineResult["status"], ReconciliationState> = {
  Match: "match",
  QuantityDiff: "quantityDiff",
  NoSubscription: "noSubscription",
  NoPrice: "noPrice",
  Adjustment: "adjustment",
};

/** DIFF-LINE-01: one row per line of Microsoft's invoice, as the API classified it. */
export interface LineRow {
  key: string;
  customer: string;
  product: string;
  subscriptionId: string | null;
  chargeType: string | null;
  state: ReconciliationState;
  microsoftQuantity: number;
  /** Licenses of the customer's subscription in the portal; null without one. */
  customerQuantity: number | null;
  cost: number;
  /** Billed to the customer on the draft statement; null before statements are generated. */
  billed: number | null;
  /** Microsoft cost − billed to the customer (at Microsoft's cost): positive means the partner loses margin. */
  difference: number;
}

export function lineRows(summary: ReconciliationSummary): LineRow[] {
  return (summary.lineResults ?? []).map((l) => ({
    key: String(l.id), customer: l.customerName ?? "—", product: l.productName ?? "—", subscriptionId: l.subscriptionId ?? null, chargeType: l.chargeType ?? null,
    state: LINE_STATES[l.status], microsoftQuantity: l.microsoftQuantity, customerQuantity: l.customerQuantity ?? null,
    cost: l.microsoftCostUsd, billed: l.billedUsd ?? null, difference: cents(l.differenceUsd),
  }));
}

/** Lines per state over the whole invoice (the API counts every line, also beyond the rows it returns); they add up to the total. */
export function lineCounts(summary: ReconciliationSummary): Record<ReconciliationState, number> {
  const c = summary.statusCounts;
  return {
    match: c?.match ?? 0, quantityDiff: c?.quantityDiff ?? 0, noSubscription: c?.noSubscription ?? 0, noPrice: c?.noPrice ?? 0, adjustment: c?.adjustment ?? 0,
  };
}

/** Quantity difference with sign (Microsoft − portal), or null when there is no portal subscription to compare. */
export function quantityDelta(r: Pick<LineRow, "microsoftQuantity" | "customerQuantity">): number | null {
  return r.customerQuantity == null ? null : r.microsoftQuantity - r.customerQuantity;
}

export interface ReconciliationKpis {
  cost: number;
  billed: number;
  margin: number;
  marginPercent: number | null;
  matchedLines: number;
  totalLines: number;
  unresolved: number;
}

/** Cost (Microsoft's invoice total), billed, margin (USD and %), matched lines over the total and the unresolved difference. */
export function reconciliationKpis(summary: ReconciliationSummary, rows: ProfitabilityRow[]): ReconciliationKpis {
  const billed = cents(rows.reduce((s, r) => s + r.revenue, 0));
  const statementsCost = cents(rows.reduce((s, r) => s + r.cost, 0));
  const margin = cents(billed - statementsCost);
  const unmapped = rows.reduce((s, r) => s + r.unmappedLines, 0) + summary.unassignedCustomers.reduce((s, u) => s + (u.lines ?? 0), 0);
  return {
    cost: summary.total,
    billed,
    margin,
    marginPercent: billed ? Math.round((margin / billed) * 1000) / 10 : null,
    // DIFF-LINE-01: with the per-line results, conciliated = every line without an unresolved state.
    matchedLines: summary.statusCounts ? Math.max(0, summary.lines - (summary.unresolvedLines ?? 0)) : Math.max(0, summary.lines - unmapped),
    totalLines: summary.lines,
    unresolved: cents(summary.variance),
  };
}

export const CYCLE = ["import", "reconcile", "review", "approve", "issue"] as const;
type CycleStep = (typeof CYCLE)[number];

/**
 * CSPHUB-UI-09: where the selected invoice is in the cycle. Imported when ingested; reconciled when every customer has a
 * statement; reviewed when no difference is left; approved when every statement is approved; issued when all are FEL.
 */
export function cycleStates(invoice: PartnerInvoice | null, summary: ReconciliationSummary | null, rows: ProfitabilityRow[] | null): Record<CycleStep, StepState> {
  const done: Record<CycleStep, boolean> = {
    import: invoice?.ingestStatus === "Ingested",
    reconcile: !!rows && rows.length > 0 && rows.every((r) => r.statementId),
    review: !!summary && unresolvedDifference(summary) === 0,
    approve: !!rows && rows.length > 0 && rows.every((r) => r.status === "Approved" || r.status === "Issued"),
    issue: !!rows && rows.length > 0 && rows.every((r) => r.status === "Issued"),
  };
  return stepStates(CYCLE, (k) => done[k]);
}

