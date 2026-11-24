import type { Order, PartnerInvoice, ProfitabilityRow, ReconciliationSummary } from "./types";

/**
 * CSPHUB-UI-07: data of the console home, computed from what the console already loads (review queue, failed
 * provisioning, the latest reconciliation). No new API endpoints.
 */
export interface ActionRow {
  key: string;
  kind: "approval" | "provisioningFailed" | "difference" | "toIssue";
  subject: string;
  href: string;
  date: string | null;
  order?: Order;
  amount?: number;
  statusText?: "unresolved" | "approvedNotIssued";
}

/** The most recent ingested invoice (by billing period, then creation), the one the reconciliation KPIs talk about. */
export function latestIngested(invoices: PartnerInvoice[]): PartnerInvoice | null {
  return [...invoices].filter((i) => i.ingestStatus === "Ingested")
    .sort((a, b) => (b.billingPeriodStart ?? b.createdAt).localeCompare(a.billingPeriodStart ?? a.createdAt))[0] ?? null;
}

/**
 * The difference still to resolve in a reconciliation: Microsoft's cost that is not in any statement yet (the API's
 * `variance`, which already includes customers without an organization). Rounded to cents; 0 means nothing blocks.
 */
export function unresolvedDifference(summary: Pick<ReconciliationSummary, "variance">): number {
  return Math.round(summary.variance * 100) / 100;
}

/** The «Requiere tu acción» rows, most urgent kind first. */
export function consoleActions({ queue, failed, invoice, summary, rows }: {
  queue: Order[] | null; failed: Order[] | null; invoice: PartnerInvoice | null; summary: ReconciliationSummary | null; rows: ProfitabilityRow[] | null;
}): ActionRow[] {
  const out: ActionRow[] = [];
  for (const o of failed ?? []) {
    out.push({ key: `f-${o.id}`, kind: "provisioningFailed", subject: o.number, href: "/portal/admin/approvals#failed", date: o.partnerReviewedAt ?? o.submittedAt ?? o.createdAt, order: o });
  }
  for (const o of queue ?? []) {
    out.push({ key: `a-${o.id}`, kind: "approval", subject: o.number, href: "/portal/admin/approvals", date: o.submittedAt ?? o.createdAt, order: o });
  }
  if (invoice && summary && rows) {
    const difference = unresolvedDifference(summary);
    if (difference !== 0 || summary.unassignedCustomers.length > 0 || rows.some((r) => r.unmappedLines > 0)) {
      out.push({ key: `d-${invoice.id}`, kind: "difference", subject: invoice.invoiceNumber, href: "/portal/admin/billing", date: invoice.ingestedAt, amount: difference, statusText: "unresolved" });
    }
    for (const r of rows.filter((x) => x.status === "Approved")) {
      out.push({ key: `s-${r.statementId ?? r.organizationId}`, kind: "toIssue", subject: r.organizationName, href: "/portal/admin/billing", date: invoice.ingestedAt, amount: r.revenue, statusText: "approvedNotIssued" });
    }
  }
  return out;
}
