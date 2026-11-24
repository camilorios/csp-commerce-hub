import type { ReconciliationState } from "../components/ui/StatusBadge";
import { stepStates, type StepState } from "../components/ui/Stepper";
import { unresolvedDifference } from "./consoleHome";
import type { PartnerInvoice, ProfitabilityRow, ReconciliationSummary, StatementStatus } from "./types";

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
    matchedLines: Math.max(0, summary.lines - unmapped),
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

