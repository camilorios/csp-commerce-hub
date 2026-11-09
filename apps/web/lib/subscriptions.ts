import type { Order, OrderLine, Subscription } from "./types";

/** NCE cancellation window when Partner Center gives no date: 7 calendar days (168 hours) after the purchase. */
export const NCE_CANCEL_WINDOW_MS = 168 * 60 * 60 * 1000;

export type CancelWindow =
  /** No term (Azure plan) or nothing known: no cancel button. */
  | { state: "none" }
  /** Just bought and Partner Center has not returned the subscription ID: it cannot be cancelled yet. */
  | { state: "awaitingId"; until: Date | null }
  | { state: "open"; until: Date; remainingMs: number }
  | { state: "closed"; until: Date };

/**
 * Cancellation window of a subscription (SUBS-NEW-01). The API's `cancelAllowedUntil` is Partner Center's
 * cancellationAllowedUntilDate (source of truth) or, for a portal purchase without it, the purchase time + 168 h.
 */
export function cancelWindow(sub: Pick<Subscription, "isTermBased" | "cancelAllowedUntil" | "cancellationAllowedUntilDate" | "purchasedAt" | "awaitingSubscriptionId">, now: Date): CancelWindow {
  const iso = sub.cancelAllowedUntil ?? sub.cancellationAllowedUntilDate
    ?? (sub.isTermBased && sub.purchasedAt ? new Date(new Date(sub.purchasedAt).getTime() + NCE_CANCEL_WINDOW_MS).toISOString() : null);
  if (!sub.isTermBased && !iso) return { state: "none" };
  const until = iso ? new Date(iso) : null;
  if (sub.awaitingSubscriptionId) return { state: "awaitingId", until };
  if (!until) return { state: "none" };
  const remainingMs = until.getTime() - now.getTime();
  return remainingMs > 0 ? { state: "open", until, remainingMs } : { state: "closed", until };
}

/** Whole days, hours and minutes left (rounded down), for "Quedan 6 d 23 h". */
export function remainingParts(ms: number): { days: number; hours: number; minutes: number } {
  const totalMinutes = Math.max(0, Math.floor(ms / 60_000));
  return { days: Math.floor(totalMinutes / 1440), hours: Math.floor((totalMinutes % 1440) / 60), minutes: totalMinutes % 60 };
}

/** Bought through the portal and not listed by Microsoft yet (up to 4 hours). */
export const isSyncing = (sub: Pick<Subscription, "pendingSourceSince">) => sub.pendingSourceSince != null;

/**
 * Lines whose purchase conditions the customer accepts before submitting (CART-TERMS-01), as the API decides: new term
 * licenses and license increases. Azure plan (no term) and one-time charges need no acceptance.
 */
export function isTermCommitment(line: Pick<OrderLine, "kind" | "termDuration" | "billingCycle" | "quantity" | "previousQuantity">): boolean {
  if (!line.termDuration || !line.billingCycle || line.billingCycle === "none") return false;
  return line.kind === "NewSubscription" || (line.kind === "QuantityChange" && line.quantity > (line.previousQuantity ?? 0));
}

export const termLines = (order: Pick<Order, "lines">) => order.lines.filter(isTermCommitment);

/**
 * How often a term line is charged, as the customer reads it: monthly, annual, or paid in full upfront (a one-year term
 * billed annually, or a three-year term billed triennially, is a single payment for the whole term).
 */
export function billingFrequency(termDuration: string | null | undefined, billingCycle: string | null | undefined): "monthly" | "annual" | "upfront" | "none" {
  if (billingCycle === "monthly") return "monthly";
  if (billingCycle === "triennial" || (billingCycle === "annual" && termDuration === "P1Y")) return "upfront";
  if (billingCycle === "annual") return "annual";
  return "none";
}
