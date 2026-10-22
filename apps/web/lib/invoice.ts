import type { Statement, StatementLine, StatementLineCategory } from "./types";

const month = new Intl.DateTimeFormat("es", { month: "long", year: "numeric", timeZone: "UTC" });

/** "Septiembre 2026" from the statement's billing period (falls back to its number). */
export function invoiceMonth(s: Pick<Statement, "periodStart" | "number">): string {
  if (!s.periodStart) return s.number;
  const text = month.format(new Date(s.periodStart));
  return text.charAt(0).toUpperCase() + text.slice(1);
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
 * proration), Azure consumption by subscription. Adjustments are kept one per line.
 */
export function sectionRows(lines: StatementLine[], category: StatementLineCategory): InvoiceRow[] {
  const rows = new Map<string, InvoiceRow>();
  for (const l of lines.filter((x) => x.category === category)) {
    const product = l.description.split(" · ")[0];
    const key = category === "Adjustment" ? l.id : category === "AzureConsumption" ? `${product}|${l.subscriptionId ?? ""}` : product;
    const row = rows.get(key) ?? { key, description: product, quantity: 0, amount: 0, periodStart: l.chargeStartDate, periodEnd: l.chargeEndDate, lines: 0 };
    if (category === "Adjustment") row.description = l.description;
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
