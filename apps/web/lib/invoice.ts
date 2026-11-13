import type { Statement, StatementLine, StatementLineCategory } from "./types";

/**
 * "Septiembre de 2026" / "September 2026" from the statement's billing period (falls back to its number). `month` is
 * `useFormat().month`, so the name follows the active language.
 */
export function invoiceMonth(s: Pick<Statement, "periodStart" | "number">, month: (iso: string) => string): string {
  return s.periodStart ? month(s.periodStart) : s.number;
}

export interface InvoiceRow {
  key: string;
  description: string;
  quantity: number;
  amount: number;
  periodStart: string | null;
  periodEnd: string | null;
  lines: number;
}

/**
 * Lines of one section, merged for reading: licenses by product (Microsoft splits them per charge type and
 * proration), Azure consumption by subscription. Adjustments and managed-services plans are kept one per line.
 */
export function sectionRows(lines: StatementLine[], category: StatementLineCategory): InvoiceRow[] {
  const rows = new Map<string, InvoiceRow>();
  for (const l of lines.filter((x) => x.category === category)) {
    const product = l.description.split(" · ")[0];
    // MANAGED-01: each managed-services plan is its own row, with its full description (percentage and base).
    const own = category === "Adjustment" || category === "ManagedService";
    const key = own ? l.id : category === "AzureConsumption" ? `${product}|${l.subscriptionId ?? ""}` : product;
    const row = rows.get(key) ?? { key, description: product, quantity: 0, amount: 0, periodStart: l.chargeStartDate, periodEnd: l.chargeEndDate, lines: 0 };
    if (own) row.description = l.description;
    // Quantities net out across purchases and cancellations of the same product.
    row.quantity += l.quantity;
    row.amount = Math.round((row.amount + l.revenue) * 100) / 100;
    if (l.chargeStartDate && (!row.periodStart || l.chargeStartDate < row.periodStart)) row.periodStart = l.chargeStartDate;
    if (l.chargeEndDate && (!row.periodEnd || l.chargeEndDate > row.periodEnd)) row.periodEnd = l.chargeEndDate;
    row.lines++;
    rows.set(key, row);
  }
  return [...rows.values()].filter((r) => r.amount !== 0 || r.quantity !== 0).sort((a, b) => b.amount - a.amount);
}
