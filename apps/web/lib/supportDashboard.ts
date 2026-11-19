import type { SupportDashboardCustomer } from "./types";

/** ADMIN-SUP-01: customer filter of the support follow-up board. */
export type PlanFilter = "all" | "withPlan" | "withoutPlan" | "withOpen";

/** Customers shown for a plan filter and a search text (name or tenant ID). */
export function filterCustomers(customers: SupportDashboardCustomer[], plan: PlanFilter, search: string): SupportDashboardCustomer[] {
  const q = search.trim().toLowerCase();
  return customers.filter((c) =>
    (plan === "all" || (plan === "withPlan" && c.hasManagedPlan) || (plan === "withoutPlan" && !c.hasManagedPlan) || (plan === "withOpen" && c.openCases > 0)) &&
    (!q || c.name.toLowerCase().includes(q) || (c.tenantId ?? "").toLowerCase().includes(q)));
}
