import type { CustomerPlan, PlanActivity, PlanTier } from "./types";
import type { ServiceLine } from "./managedServices";

/**
 * PLANS-CAT-01: helpers for the matrix of what each managed-services plan includes. A level is the support line that
 * attends the activity in that plan: 0 = not included (the customer is redirected to the sales team), 1-3 = L1-L3.
 */
export const planTiers: PlanTier[] = ["Business", "Enterprise", "VIP"];

export type LevelKey = "none" | "L1" | "L2" | "L3";

export function levelKey(level: number | undefined): LevelKey {
  return level === 1 ? "L1" : level === 2 ? "L2" : level === 3 ? "L3" : "none";
}

export const levelOf = (activity: Pick<PlanActivity, "levels">, tier: PlanTier): number => activity.levels[tier] ?? 0;

export interface AreaGroup {
  area: string;
  activities: PlanActivity[];
}

/** Activities grouped by area in the matrix order, filtered by a case- and accent-insensitive text and a plan. */
export function groupByArea(activities: PlanActivity[], query = "", onlyIncludedIn: PlanTier | null = null): AreaGroup[] {
  const needle = fold(query.trim());
  const groups = new Map<string, PlanActivity[]>();
  for (const a of activities) {
    if (needle && !fold(`${a.area} ${a.name}`).includes(needle)) continue;
    if (onlyIncludedIn && levelOf(a, onlyIncludedIn) === 0) continue;
    groups.set(a.area, [...(groups.get(a.area) ?? []), a]);
  }
  return [...groups].map(([area, list]) => ({ area, activities: list }));
}

/** The customer's plan on one service line, or null without one. */
export function tierOf(plan: CustomerPlan | null | undefined, line: ServiceLine): PlanTier | null {
  return plan?.lines.find((l) => l.serviceLine === line)?.tier ?? null;
}

/** How many activities a plan includes. */
export const includedCount = (activities: PlanActivity[], tier: PlanTier): number => activities.filter((a) => levelOf(a, tier) > 0).length;

const fold = (text: string) => text.normalize("NFD").replace(/\p{M}/gu, "").toLowerCase();
