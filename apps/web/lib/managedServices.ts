import type { CatalogItem, OrderLine } from "./types";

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

/** "10", "12.5": the percentage without trailing zeros. */
export const percentText = (value: number): string => String(Math.round(value * 100) / 100);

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
