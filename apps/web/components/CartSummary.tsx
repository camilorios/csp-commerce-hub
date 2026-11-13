"use client";

import { useTranslations } from "next-intl";
import { useFormat } from "../lib/i18n";
import { isPercentLine, percentText } from "../lib/managedServices";
import type { BillingCycleCode, Order } from "../lib/types";

const cycles: BillingCycleCode[] = ["monthly", "annual", "triennial", "none"];
const isCycle = (value: string): value is BillingCycleCode => (cycles as string[]).includes(value);

/**
 * Totals of a cart by billing cycle. Charges of different cycles are never added into one number (Diagnóstico P0-02):
 * each cycle has its own line, plus a clearly labelled monthly estimate when the cart mixes cycles.
 */
export function CartSummary({ order }: { order: Pick<Order, "totalsByCycle" | "estimatedMonthlyUsd" | "lines"> }) {
  const totals = order.totalsByCycle ?? [];
  const mixed = totals.length > 1;
  const hasChange = order.lines.some((l) => l.kind !== "NewSubscription");
  const t = useTranslations("cartSummary");
  const lineNames = useTranslations("managed.line");
  const format = useFormat();
  // MANAGED-01: percentage plans have no amount until the statement of account; they are listed by their percentage.
  const percentLines = order.lines.filter(isPercentLine);
  return (
    <div className="cycle-totals">
      {totals.length === 0 && percentLines.length === 0 && <p className="muted small">{t("noCharges")}</p>}
      {percentLines.map((l) => (
        <p key={l.id} className="summary-total">
          <span>{t("managedCharge", { line: lineNames(l.serviceLine ?? l.percentBase ?? "Microsoft365") })}</span>
          <strong>{t("managedPercent", { percent: percentText(l.percentOfStatement!) })}</strong>
        </p>
      ))}
      {percentLines.length > 0 && <p className="muted small">{t("managedNote")}</p>}
      {totals.map((total) => (
        <p key={total.billingCycle} className="summary-total">
          <span>{isCycle(total.billingCycle) ? t(`charge.${total.billingCycle}`) : total.billingCycle}</span>
          <strong>{format.usd(total.totalUsd)}</strong>
        </p>
      ))}
      {mixed && (
        <p className="summary-total estimate">
          <span>{t("monthlyEquivalent")} <span className="muted small">{t("estimated")}</span></span>
          <strong>{format.usd(order.estimatedMonthlyUsd)}</strong>
        </p>
      )}
      {hasChange && (
        <p className="muted small">
          {t("prorationNote")}
        </p>
      )}
    </div>
  );
}
