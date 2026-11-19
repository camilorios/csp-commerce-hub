import type { Messages } from "../i18n/messages";
import type { Me } from "./types";
import { isFinance, isPartnerManager } from "./permissions";

/** Destinations; `label` and `description` are message keys in the `nav` namespace (Diagnóstico UX-12). */
export interface NavItem {
  href: string;
  label: NavKey;
  description?: NavKey;
}

export type NavKey = keyof Messages["nav"];

/** The customer's Marketplace (catalog); "Comprar" and "¿Qué licencia necesito?" on the home page lead here (SUPPORT-03). */
export const MARKETPLACE_PATH = "/portal/catalog";

/** «Mis casos» (SUPPORT-04). */
export const MY_CASES_PATH = "/portal/support";
/** «Qué incluye mi plan» (PLANS-CAT-01). */
export const PLAN_PATH = "/portal/plan";

/** Customer self-service portal: what a customer's users see for their own organization. */
export function customerNavigation(me: Me): NavItem[] {
  if (me.organizations.length === 0) return [];
  return [
    { href: "/portal", label: "home" },
    { href: MARKETPLACE_PATH, label: "marketplace" },
    { href: "/portal/solutions", label: "solutions" },
    { href: "/portal/learning", label: "learning" },
    { href: "/portal/subscriptions", label: "subscriptions" },
    { href: "/portal/orders", label: "orders" },
    // PLANS-CAT-01: what the customer's managed-services plan includes.
    { href: PLAN_PATH, label: "plan" },
    { href: "/portal/statements", label: "statements" },
    // SUPPORT-04: the customer follows their support cases (read only; they write in the chat).
    { href: MY_CASES_PATH, label: "myCases" },
  ];
}

/** Partner console: operations for the CSP partner's own staff. */
export function partnerNavigation(me: Me): NavItem[] {
  const items: NavItem[] = [];
  if (!me.isPartnerStaff) return items;
  items.push({ href: "/portal/admin", label: "summary", description: "summaryDescription" });
  if (isPartnerManager(me)) {
    items.push(
      { href: "/portal/admin/approvals", label: "approvals", description: "approvalsDescription" },
      { href: "/portal/admin/support", label: "support", description: "supportDescription" },
      { href: "/portal/admin/support/dashboard", label: "supportDashboard", description: "supportDashboardDescription" },
      { href: "/portal/admin/quotes", label: "quotes", description: "quotesDescription" },
      { href: "/portal/admin/organizations", label: "organizations", description: "organizationsDescription" },
      { href: "/portal/admin/catalog", label: "catalog", description: "catalogDescription" },
      { href: "/portal/admin/use-cases", label: "useCases", description: "useCasesDescription" },
      { href: "/portal/admin/sync", label: "sync", description: "syncDescription" },
      // SYNC-ONLINE-01: platform admins and operators (support).
      { href: "/portal/admin/changes", label: "changes", description: "changesDescription" },
    );
  }
  if (isFinance(me)) {
    items.push({ href: "/portal/admin/billing", label: "billing", description: "billingDescription" });
  }
  return items;
}

/** Kept for callers that need every reachable destination. */
export function navigationFor(me: Me): NavItem[] {
  return [...customerNavigation(me), ...partnerNavigation(me)];
}

export const isConsolePath = (pathname: string) => pathname.startsWith("/portal/admin");
