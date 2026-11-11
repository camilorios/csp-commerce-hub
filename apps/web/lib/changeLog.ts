import type { ChangeResult, SubscriptionChange } from "./types";

/** CHANGELOG-APPLIED-01: the steps of a change, in the order they happen; Pending and Succeeded are earlier entries. */
export const changeResults: ChangeResult[] = ["Requested", "Sent", "Applied", "NotConfirmed", "Rejected", "Failed", "Withdrawn", "Detected", "Pending", "Succeeded"];
export const resultTone: Record<ChangeResult, string> = {
  Requested: "info", Sent: "warn", Applied: "ok", NotConfirmed: "bad", Rejected: "info", Failed: "bad", Withdrawn: "info", Detected: "info",
  Pending: "warn", Succeeded: "ok",
};
const stepOrder = (r: ChangeResult) => changeResults.indexOf(r);

/** Rows of one order together, oldest step first (Solicitado → Enviado a Microsoft → Aplicado); rows without an order stay alone. */
export function groupByOrder(rows: SubscriptionChange[]): { key: string; orderNumber: string | null; rows: SubscriptionChange[] }[] {
  const groups: { key: string; orderNumber: string | null; rows: SubscriptionChange[] }[] = [];
  const byOrder = new Map<string, SubscriptionChange[]>();
  for (const row of rows) {
    const key = row.orderId ?? row.orderNumber;
    if (!key) {
      groups.push({ key: row.id, orderNumber: null, rows: [row] });
      continue;
    }
    let group = byOrder.get(key);
    if (!group) {
      group = [];
      byOrder.set(key, group);
      groups.push({ key, orderNumber: row.orderNumber ?? null, rows: group });
    }
    group.push(row);
  }
  for (const g of groups) {
    g.rows.sort((a, b) => a.occurredAt.localeCompare(b.occurredAt) || stepOrder(a.result) - stepOrder(b.result));
  }
  return groups;
}
