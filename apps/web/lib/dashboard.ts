import { availableActions } from "./permissions";
import { normalize } from "./search";
import type { CatalogItem, Me, Order, Statement, Subscription } from "./types";
import { isPercentPlan } from "./managedServices";

/**
 * Data for the customer home panel (Diagnóstico UX-10), computed in the browser from what the portal already loads:
 * subscriptions, orders, statements and the catalog. No new API calls or model changes.
 */

const DAY_MS = 24 * 60 * 60 * 1000;
const cycleMonths: Record<string, number> = { monthly: 1, annual: 12, triennial: 36 };

export const isActive = (s: Subscription) => s.status?.toLowerCase() === "active" && !s.missingFromSourceSince;

/**
 * Monthly equivalent of the active subscriptions (unit price × quantity ÷ months in the billing cycle). Subscriptions
 * without a price in the catalog are counted apart so the panel can say the estimate is partial.
 */
export function monthlyEstimate(subs: Subscription[]): { totalUsd: number; priced: number; unpriced: number } {
  let totalUsd = 0;
  let priced = 0;
  let unpriced = 0;
  for (const s of subs.filter(isActive)) {
    const months = cycleMonths[(s.billingCycle ?? "").toLowerCase()];
    if (s.unitPriceUsd == null || !months) {
      unpriced++;
      continue;
    }
    totalUsd += (s.unitPriceUsd * s.quantity) / months;
    priced++;
  }
  return { totalUsd: Math.round(totalUsd * 100) / 100, priced, unpriced };
}

/** The most recent monthly statement the customer can see (approved or issued), or null. */
export function latestStatement(statements: Statement[]): Statement | null {
  return [...statements].sort((a, b) => (b.periodStart ?? b.number).localeCompare(a.periodStart ?? a.number))[0] ?? null;
}

export interface Renewal {
  subscription: Subscription;
  daysLeft: number;
}

/** Active subscriptions whose commitment ends in the next `days` days, soonest first. */
export function upcomingRenewals(subs: Subscription[], now: Date, days = 30): Renewal[] {
  return subs.filter(isActive).flatMap((s) => {
    if (!s.commitmentEndDate) return [];
    const daysLeft = Math.ceil((new Date(s.commitmentEndDate).getTime() - now.getTime()) / DAY_MS);
    return daysLeft >= 0 && daysLeft <= days ? [{ subscription: s, daysLeft }] : [];
  }).sort((a, b) => a.daysLeft - b.daysLeft);
}

/** Orders the signed-in user can approve right now (same rules as the order page, including segregation of duties). */
export function awaitingMyApproval(orders: Order[], me: Me): Order[] {
  return orders.filter((o) => availableActions(o, me).includes("approveAsCustomer"));
}

/** Latest submitted orders (carts are left out), newest first. */
export function recentOrders(orders: Order[], count = 5): Order[] {
  const when = (o: Order) => o.submittedAt ?? o.createdAt;
  return orders.filter((o) => o.status !== "Draft").sort((a, b) => when(b).localeCompare(when(a))).slice(0, count);
}

export interface Recommendation {
  id: RecommendationId;
  title: string;
  /** Licenses of the plans that triggered the rule and the largest of those plans, for the reason message. */
  licenses: number;
  plan: string;
  item: CatalogItem;
}

/** Each id has its reason in messages/*.json (`dashboard.reason.<id>`, with {n} and {plan}). */
export type RecommendationId = "copilot" | "business-premium" | "e5-security" | "teams";

interface Rule {
  id: RecommendationId;
  /** Owned plans (normalized names) that trigger the rule. */
  owns: RegExp;
  /** Plans that make it pointless (already has it or something that includes it). */
  unless: RegExp;
  /** Catalog item to suggest (normalized name). */
  target: RegExp;
  title: string;
}

// Simple, explainable rules on what the customer already has. They match by product name, so a rule whose product is
// not in this customer's catalog just doesn't show (Diagnóstico 4.4 tracks moving rules to the database).
const rules: Rule[] = [
  {
    id: "copilot",
    owns: /\b(microsoft 365 e3|microsoft 365 e5|office 365 e3|office 365 e5|business standard|business premium)\b/,
    unless: /\bcopilot\b/,
    target: /\bmicrosoft 365 copilot\b|\bcopilot\b/,
    title: "Microsoft 365 Copilot",
  },
  {
    id: "business-premium",
    owns: /\bbusiness (basic|standard)\b/,
    unless: /\bbusiness premium\b|\b(microsoft 365|office 365) e[35]\b/,
    target: /\bbusiness premium\b/,
    title: "Microsoft 365 Business Premium",
  },
  {
    id: "e5-security",
    owns: /\bmicrosoft 365 e3\b/,
    unless: /\be5\b/,
    target: /\be5 security\b/,
    title: "Microsoft 365 E5 Security",
  },
  {
    id: "teams",
    owns: /\b(sin|no) teams\b/,
    unless: /\bteams (essentials|enterprise|premium)\b/,
    target: /\bteams (enterprise|essentials)\b/,
    title: "Microsoft Teams",
  },
];

const planName = (s: Subscription) => s.friendlyName ?? s.offerName ?? "";

/** Up to `max` suggestions for products the customer doesn't have yet, each pointing to an item in their catalog. */
export function recommendations(subs: Subscription[], catalog: CatalogItem[], max = 3): Recommendation[] {
  const owned = subs.filter(isActive).map((s) => ({ s, name: normalize(`${s.offerName ?? ""} ${s.friendlyName ?? ""}`) }));
  const ownedText = owned.map((o) => o.name).join(" | ");
  const result: Recommendation[] = [];
  for (const rule of rules) {
    const matching = owned.filter((o) => rule.owns.test(o.name));
    if (matching.length === 0 || rule.unless.test(ownedText)) continue;
    const item = catalog.filter((i) => !i.isQuoteOnly && !isPercentPlan(i) && rule.target.test(normalize(i.name)))
      .sort((a, b) => (a.price?.unitPriceUsd ?? Number.MAX_VALUE) - (b.price?.unitPriceUsd ?? Number.MAX_VALUE))[0];
    if (!item) continue;
    const top = [...matching].sort((a, b) => b.s.quantity - a.s.quantity)[0].s;
    const licenses = matching.reduce((sum, o) => sum + o.s.quantity, 0);
    result.push({ id: rule.id, title: rule.title, licenses, plan: planName(top), item });
    if (result.length >= max) break;
  }
  return result;
}

/** CSPHUB-UI-12: one row of «Para revisar» on the customer home. */
export type ReviewItem =
  | { kind: "renewal"; key: string; date: string | null; renewal: Renewal }
  | { kind: "approval"; key: string; date: string | null; order: Order }
  | { kind: "failed"; key: string; date: string | null; order: Order }
  | { kind: "statement"; key: string; date: string | null; statement: Statement };

/** Licenses on active subscriptions (seats the customer pays for today). */
export function activeLicenses(subs: Subscription[]): number {
  return subs.filter(isActive).reduce((sum, s) => sum + s.quantity, 0);
}

/**
 * CSPHUB-UI-12: what waits on the customer, most urgent first: failed provisioning, orders awaiting my approval,
 * renewals in the next 30 days and a statement issued in the last `newDays` days.
 */
export function reviewItems({ orders, renewals, statements, me, now, newDays = 30 }: {
  orders: Order[] | null; renewals: Renewal[] | null; statements: Statement[] | null; me: Me; now: Date; newDays?: number;
}): ReviewItem[] {
  const items: ReviewItem[] = [];
  for (const o of orders ?? []) {
    if (o.status === "ProvisioningFailed") items.push({ kind: "failed", key: `failed-${o.id}`, date: o.submittedAt ?? o.createdAt, order: o });
  }
  for (const o of orders ? awaitingMyApproval(orders, me) : []) items.push({ kind: "approval", key: `approval-${o.id}`, date: o.submittedAt ?? o.createdAt, order: o });
  for (const r of renewals ?? []) items.push({ kind: "renewal", key: `renewal-${r.subscription.id}`, date: r.subscription.commitmentEndDate ?? null, renewal: r });
  const latest = statements ? latestStatement(statements) : null;
  if (latest?.issuedAt && now.getTime() - new Date(latest.issuedAt).getTime() <= newDays * DAY_MS) {
    items.push({ kind: "statement", key: `statement-${latest.id}`, date: latest.issuedAt, statement: latest });
  }
  return items;
}
