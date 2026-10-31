import { formatUsd } from "../lib/format";
import type { BillingCycleCode, Order } from "../lib/types";

export const cycleChargeLabel: Record<BillingCycleCode, string> = {
  monthly: "Cargo mensual",
  annual: "Cargo anual (al aprovisionar)",
  triennial: "Cargo trienal (al aprovisionar)",
  none: "Cargo único",
};

/**
 * Totals of a cart by billing cycle. Charges of different cycles are never added into one number (Diagnóstico P0-02):
 * each cycle has its own line, plus a clearly labelled monthly estimate when the cart mixes cycles.
 */
export function CartSummary({ order }: { order: Pick<Order, "totalsByCycle" | "estimatedMonthlyUsd" | "lines"> }) {
  const totals = order.totalsByCycle ?? [];
  const mixed = totals.length > 1;
  const hasChange = order.lines.some((l) => l.kind !== "NewSubscription");
  return (
    <div className="cycle-totals">
      {totals.length === 0 && <p className="muted small">Sin cargos todavía.</p>}
      {totals.map((t) => (
        <p key={t.billingCycle} className="summary-total">
          <span>{cycleChargeLabel[t.billingCycle as BillingCycleCode] ?? t.billingCycle}</span>
          <strong>{formatUsd(t.totalUsd)}</strong>
        </p>
      ))}
      {mixed && (
        <p className="summary-total estimate">
          <span>Estimado mensual equivalente <span className="muted small">(estimado)</span></span>
          <strong>{formatUsd(order.estimatedMonthlyUsd)}</strong>
        </p>
      )}
      {hasChange && (
        <p className="muted small">
          Los cambios de licencias se cobran prorrateados por los días que faltan del periodo; el importe mostrado es el de un periodo completo.
        </p>
      )}
    </div>
  );
}
