import type { Order, OrderLine, Subscription } from "./types";

/**
 * The portal's cancellation and reduction window after a purchase (SUBS-QTY-01): 6 days (144 hours), a day earlier than
 * Microsoft's 7 as a safety margin. The API sends its configured value (`cancellationWindowHours`); this is the default.
 */
export const PORTAL_WINDOW_HOURS = 144;
export const PORTAL_CANCEL_WINDOW_MS = PORTAL_WINDOW_HOURS * 60 * 60 * 1000;

export type CancelWindow =
  /** No term (Azure plan) or nothing known: no cancel button. */
  | { state: "none" }
  /** Just bought and Partner Center has not returned the subscription ID: it cannot be cancelled yet. */
  | { state: "awaitingId"; until: Date | null }
  | { state: "open"; until: Date; remainingMs: number }
  | { state: "closed"; until: Date };

/**
 * Cancellation window of a subscription (SUBS-NEW-01, SUBS-QTY-01). The API's `cancelAllowedUntil` is the portal's
 * deadline: the earlier of Partner Center's cancellationAllowedUntilDate minus the margin (24 h) and, for a portal
 * purchase, the purchase time + 144 h. Without it, the purchase time + the portal window.
 */
export function cancelWindow(sub: Pick<Subscription, "isTermBased" | "cancelAllowedUntil" | "purchasedAt" | "awaitingSubscriptionId"> & { cancellationWindowHours?: number }, now: Date): CancelWindow {
  const windowMs = (sub.cancellationWindowHours ?? PORTAL_WINDOW_HOURS) * 3_600_000;
  const iso = sub.cancelAllowedUntil
    ?? (sub.isTermBased && sub.purchasedAt ? new Date(new Date(sub.purchasedAt).getTime() + windowMs).toISOString() : null);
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

export type QuantityChangeCheck =
  /** The card shows no license control (Azure plan, non-NCE, not active). */
  | { allowed: false; reason: "notSupported" | "notSynced" | "pending" }
  | { allowed: true };

/**
 * Whether the licenses of a subscription can be changed from "Mis suscripciones" (SUBS-QTY-01), as the API decides:
 * NCE license subscriptions that are active and synced, without another change in progress.
 */
export function quantityChangeCheck(sub: Pick<Subscription, "supportsQuantityChange" | "awaitingSubscriptionId" | "quantityChange" | "isTrial">): QuantityChangeCheck {
  if (!sub.supportsQuantityChange || sub.isTrial) return { allowed: false, reason: "notSupported" };
  if (sub.awaitingSubscriptionId) return { allowed: false, reason: "notSynced" };
  const state = sub.quantityChange?.state;
  if (state === "PendingApproval" || state === "Applying" || (state === "Failed" && sub.quantityChange?.code === "subscription-quantity-needs-reconciliation")) {
    return { allowed: false, reason: "pending" };
  }
  return { allowed: true };
}

/**
 * The quantity a reduction may go down to: 1 inside the portal's window (Cancelar removes the subscription); after it,
 * only the licenses added recently (read from Partner Center on request), otherwise the current quantity.
 */
export function minimumQuantity(current: number, windowOpen: boolean, planMinimum: number | null | undefined, refundable?: { currentQuantity: number; reducibleQuantity: number } | null): number {
  const floor = Math.max(1, planMinimum ?? 1);
  if (windowOpen) return floor;
  if (refundable) return Math.max(floor, refundable.currentQuantity - refundable.reducibleQuantity);
  return current;
}
