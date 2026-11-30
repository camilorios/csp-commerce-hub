import type { Messages } from "../i18n/messages";
import type { Me } from "./types";
import { isFinance, isPartnerManager } from "./permissions";
import { canSeeLicenseInsightConsole, canSeeLicenseUsage, LICENSE_INSIGHT_CONSOLE_PATH, LICENSE_USAGE_PATH } from "./licenseInsight";

/** Destinations; `label` and `description` are message keys in the `nav` namespace (Diagnóstico UX-12). */
export interface NavItem {
  href: string;
  label: NavKey;
  description?: NavKey;
  /** CSPHUB-UI-05/06: section of the v2 sidebar (message key `nav.groups.<group>`). */
  group?: NavGroup;
}

/** Console groups (partner) and self-service destinations (customer), in sidebar order. */
export const partnerGroups = ["operation", "commercial", "finance", "platform"] as const;
export const customerGroups = ["home", "buy", "subscriptions", "statements", "help", "more"] as const;
export type NavGroup = (typeof partnerGroups)[number] | (typeof customerGroups)[number];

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
  const items: NavItem[] = [
    { href: "/portal", label: "home", group: "home" },
    { href: MARKETPLACE_PATH, label: "marketplace", group: "buy" },
    { href: "/portal/solutions", label: "solutions", group: "buy" },
    { href: "/portal/learning", label: "learning", group: "help" },
    { href: "/portal/subscriptions", label: "subscriptions", group: "subscriptions" },
    { href: "/portal/orders", label: "orders", group: "more" },
    // PLANS-CAT-01: what the customer's managed-services plan includes.
    { href: PLAN_PATH, label: "plan", group: "more" },
    { href: "/portal/statements", label: "statements", group: "statements" },
    // SUPPORT-04: the customer follows their support cases (read only; they write in the chat).
    { href: MY_CASES_PATH, label: "myCases", group: "help" },
  ];
  // LICENSE-INSIGHT-01 (phase 2): «Uso de licencias», only for the customer's Global Administrator and with the feature on.
  if (canSeeLicenseUsage(me)) items.push({ href: LICENSE_USAGE_PATH, label: "licenseUsage", group: "subscriptions" });
  return items;
}

/** Partner console: operations for the CSP partner's own staff. */
export function partnerNavigation(me: Me): NavItem[] {
  const items: NavItem[] = [];
  if (!me.isPartnerStaff) return items;
  items.push({ href: "/portal/admin", label: "summary", description: "summaryDescription", group: "operation" });
  // RENEWALS-30D-01: every partner role (the API's PartnerStaff policy).
  items.push({ href: "/portal/admin/renewals", label: "renewals", description: "renewalsDescription", group: "operation" });
  if (isPartnerManager(me)) {
    items.push(
      { href: "/portal/admin/approvals", label: "approvals", description: "approvalsDescription", group: "operation" },
      { href: "/portal/admin/support", label: "support", description: "supportDescription", group: "platform" },
      { href: "/portal/admin/support/dashboard", label: "supportDashboard", description: "supportDashboardDescription", group: "platform" },
      { href: "/portal/admin/quotes", label: "quotes", description: "quotesDescription", group: "commercial" },
      // CSPHUB-UI Fase 2: console purchase wizard (the API still only lets members of the organization create orders).
      { href: "/portal/admin/new-sale", label: "newSale", description: "newSaleDescription", group: "commercial" },
      { href: "/portal/admin/organizations", label: "organizations", description: "organizationsDescription", group: "operation" },
      { href: "/portal/admin/catalog", label: "catalog", description: "catalogDescription", group: "commercial" },
      { href: "/portal/admin/use-cases", label: "useCases", description: "useCasesDescription", group: "commercial" },
      { href: "/portal/admin/sync", label: "sync", description: "syncDescription", group: "platform" },
      // SYNC-ONLINE-01: platform admins and operators (support).
      { href: "/portal/admin/changes", label: "changes", description: "changesDescription", group: "operation" },
    );
  }
  // LICENSE-INSIGHT-01 (phase 2): every partner role reads it; only ManageOrganizations relaunches (on the page).
  if (canSeeLicenseInsightConsole(me)) {
    items.push({ href: LICENSE_INSIGHT_CONSOLE_PATH, label: "licenseInsight", description: "licenseInsightDescription", group: "operation" });
  }
  if (isFinance(me)) {
    items.push({ href: "/portal/admin/billing", label: "billing", description: "billingDescription", group: "finance" });
  }
  return items;
}

/** CSPHUB-UI-05/06: items grouped in the v2 sidebar's order (empty groups left out; item order kept within a group). */
export function groupNavigation<G extends NavGroup>(items: NavItem[], groups: readonly G[], order: readonly string[] = []): { group: G; items: NavItem[] }[] {
  const rank = (i: NavItem) => (order.indexOf(i.href) === -1 ? Number.MAX_SAFE_INTEGER : order.indexOf(i.href));
  return groups.map((group) => ({ group, items: items.filter((i) => i.group === group).sort((a, b) => rank(a) - rank(b)) }))
    .filter((g) => g.items.length > 0);
}

/** Order of the console items inside their groups (CSPHUB-UI-05). */
export const partnerOrder = [
  "/portal/admin", "/portal/admin/organizations", "/portal/admin/license-insight", "/portal/admin/approvals", "/portal/admin/renewals", "/portal/admin/changes",
  "/portal/admin/new-sale", "/portal/admin/catalog", "/portal/admin/use-cases", "/portal/admin/quotes",
  "/portal/admin/billing",
  "/portal/admin/sync", "/portal/admin/support", "/portal/admin/support/dashboard",
] as const;

/** The navigation item a path belongs to (the longest matching href). */
export function currentItem(items: NavItem[], pathname: string): NavItem | undefined {
  return [...items].sort((a, b) => b.href.length - a.href.length).find((i) => pathname === i.href || (i.href !== "/portal" && pathname.startsWith(`${i.href}/`)));
}

/** Kept for callers that need every reachable destination. */
export function navigationFor(me: Me): NavItem[] {
  return [...customerNavigation(me), ...partnerNavigation(me)];
}

export const isConsolePath = (pathname: string) => pathname.startsWith("/portal/admin");
