import type { CatalogItem, ManagedPlanEnrollment, OrderLine } from "./types";

/**
 * MANAGED-01: managed-services plans (Business, Enterprise, VIP) priced as a percentage of the customer's monthly
 * statement of account, independent per service line: Microsoft 365 (the licensing tenant) and Microsoft Azure.
 */
export type ServiceLine = "Microsoft365" | "Azure";

/** Display order of the service lines in the marketplace. */
export const serviceLines: ServiceLine[] = ["Microsoft365", "Azure"];

type PercentFields = Pick<CatalogItem, "pricingModel" | "percentOfStatement">;

/** True for a plan charged as a percentage of the statement (no fixed price). */
export const isPercentPlan = (item: PercentFields): boolean =>
  item.pricingModel === "PercentOfStatement" && typeof item.percentOfStatement === "number";

/** True for an order line of a percentage plan: its amount is calculated in the statement of account. */
export const isPercentLine = (line: Pick<OrderLine, "percentOfStatement">): boolean => typeof line.percentOfStatement === "number";

/**
 * "10", "12.5": the percentage without trailing zeros, rounded to 2 decimals half away from zero, exactly as the statement
 * prints it (ManagedServicePlans.PercentText, decimal "0.##"). Scaled through its decimal text: `value * 100` is binary
 * (70.225 * 100 = 7022.4999…) and showed 70.22 where the statement says 70.23.
 */
export const percentText = (value: number): string => {
  const scaled = Number(`${Math.abs(value)}e2`);
  const cents = Math.round(Number.isFinite(scaled) ? scaled : Math.abs(value) * 100);
  return String((value < 0 && cents !== 0 ? -cents : cents) / 100);
};

export interface ServiceLineGroup<T> {
  line: ServiceLine;
  plans: T[];
}

/** Percentage plans grouped by service line (Microsoft 365 first), each from the lowest percentage up. */
export function groupByServiceLine<T extends PercentFields & Pick<CatalogItem, "serviceLine" | "name">>(items: T[]): ServiceLineGroup<T>[] {
  return serviceLines
    .map((line) => ({
      line,
      plans: items
        .filter((i) => isPercentPlan(i) && i.serviceLine === line)
        .sort((a, b) => (a.percentOfStatement ?? 0) - (b.percentOfStatement ?? 0) || a.name.localeCompare(b.name)),
    }))
    .filter((g) => g.plans.length > 0);
}

/**
 * MANAGED-02: what the partner's console shows for a customer's plan (enrollment). "Ending" is an active plan with an end
 * date still ahead (charged until then, its line already free); "Ended" is one past its end, or released/discarded.
 */
export type EnrollmentState = "Requested" | "PendingConfirmation" | "Active" | "Ending" | "Ended";

type EnrollmentFields = Pick<ManagedPlanEnrollment, "status" | "endsAt">;

export function enrollmentState(e: EnrollmentFields, now: Date = new Date()): EnrollmentState {
  if (e.status === "Ended") return "Ended";
  if (e.endsAt) return new Date(e.endsAt) < now ? "Ended" : "Ending";
  return e.status;
}

/** "Finalizar": an active or unconfirmed plan without an end date (a reserved one ends by rejecting or cancelling its order). */
export const canEndPlan = (e: EnrollmentFields): boolean =>
  !e.endsAt && (e.status === "Active" || e.status === "PendingConfirmation");

/** "Confirmar": a plan delivered before MANAGED-02, not charged until the partner confirms it. */
export const canConfirmPlan = (e: EnrollmentFields): boolean => !e.endsAt && e.status === "PendingConfirmation";
