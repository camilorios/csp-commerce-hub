import type { Order, OrderLine, Subscription, SubscriptionSyncStatus } from "./types";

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

/**
 * SYNC-ONLINE-01: whether "Mis suscripciones" is waiting for something that changes on its own (a change pending approval
 * or being applied in Microsoft, a purchase Microsoft has not listed yet, a refresh in progress). The page polls lightly
 * while it is.
 */
export function hasPendingWork(
  subs: readonly Pick<Subscription, "pendingSourceSince" | "quantityChange">[] | null | undefined,
  status: Pick<SubscriptionSyncStatus, "hasPendingChanges" | "refreshing"> | null | undefined,
): boolean {
  if (status?.hasPendingChanges || status?.refreshing) return true;
  return (subs ?? []).some((s) => s.pendingSourceSince != null || s.quantityChange?.state === "PendingApproval" || s.quantityChange?.state === "Applying");
}

/**
 * The polling interval in ms, or false to stop: every `pollSeconds` while there is pending work, for at most
 * `maxMinutes` since it started (the "Actualizar" button or a new change starts a new window).
 */
export function pollInterval(pending: boolean, startedAt: number | null, now: number, pollSeconds = 10, maxMinutes = 5): number | false {
  if (!pending || startedAt == null) return false;
  return now - startedAt < maxMinutes * 60_000 ? Math.max(2, pollSeconds) * 1000 : false;
}

/** "Actualizado hace X": the largest whole unit since the last read from Microsoft. */
export function sinceParts(iso: string | null | undefined, now: Date): { unit: "now" | "minutes" | "hours" | "days"; count: number } | null {
  if (!iso) return null;
  const minutes = Math.max(0, Math.floor((now.getTime() - new Date(iso).getTime()) / 60_000));
  if (minutes < 1) return { unit: "now", count: 0 };
  if (minutes < 60) return { unit: "minutes", count: minutes };
  if (minutes < 48 * 60) return { unit: "hours", count: Math.floor(minutes / 60) };
  return { unit: "days", count: Math.floor(minutes / 1440) };
}

/** A change that was already sent to Microsoft and may take a few minutes to show (SYNC-ONLINE-01). */
export const isPropagating = (sub: Pick<Subscription, "quantityChange">) =>
  sub.quantityChange?.state === "Applying" && (sub.quantityChange.orderStatus === "Provisioning" || sub.quantityChange.orderStatus === "Provisioned");

/** CSPHUB-UI-08: the state a subscription shows in "Mis suscripciones" (one tone per state, see StatusBadge). */
export function subscriptionState(sub: Pick<Subscription, "status" | "missingFromSourceSince" | "pendingSourceSince" | "commitmentEndDate">, now: Date, renewalDays = 30):
  "active" | "renewing" | "suspended" | "inactive" | "missing" | "syncing" {
  if (sub.missingFromSourceSince) return "missing";
  const status = (sub.status ?? "").toLowerCase();
  if (status === "suspended") return "suspended";
  if (status !== "active") return "inactive";
  if (sub.pendingSourceSince) return "syncing";
  if (sub.commitmentEndDate) {
    const days = (new Date(sub.commitmentEndDate).getTime() - now.getTime()) / 86_400_000;
    if (days >= 0 && days <= renewalDays) return "renewing";
  }
  return "active";
}

export type SubscriptionFilter = "all" | "active" | "renewing" | "suspended" | "other";

/**
 * The chips of "Mis suscripciones", one per state so their counts add up to the total: all; active (also while a change
 * syncs); renewing in the next 30 days; suspended; other (inactive in Microsoft or no longer found there).
 */
export function subscriptionFilter(sub: Pick<Subscription, "status" | "missingFromSourceSince" | "pendingSourceSince" | "commitmentEndDate">, filter: SubscriptionFilter, now: Date): boolean {
  if (filter === "all") return true;
  const state = subscriptionState(sub, now);
  if (filter === "active") return state === "active" || state === "syncing";
  if (filter === "other") return state === "inactive" || state === "missing";
  return state === filter;
}

/** "/mes", "/año" or "/3 años" after a charge, by billing cycle (message `subscriptions.chargeSuffix`). */
export function chargeSuffix(billingCycle: string | null | undefined): "monthly" | "annual" | "triennial" {
  const cycle = (billingCycle ?? "").toLowerCase();
  return cycle === "annual" || cycle === "triennial" ? cycle : "monthly";
}
