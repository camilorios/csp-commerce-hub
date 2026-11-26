import { normalize } from "./search";
import type { MyOrganization, Order, OrganizationSummary, Subscription } from "./types";

/** CSPHUB-UI Fase 2 · Ctrl K: one result of the global search and where it leads. */
export interface PaletteItem {
  key: string;
  label: string;
  hint?: string;
  href: string;
  /** Switches the selected company before navigating (the user's own companies, their orders and subscriptions). */
  organizationId?: string;
}

export type PaletteKind = "navigation" | "customers" | "orders" | "subscriptions";
export interface PaletteGroup { kind: PaletteKind; items: PaletteItem[] }

export const PALETTE_LIMIT = 5;
const SECTIONS_WITHOUT_QUERY = 8;

/** Every word of the query appears in the text (accents and case ignored), like the marketplace search. */
export function matches(text: string, query: string): boolean {
  const words = normalize(query).split(" ").filter(Boolean);
  if (words.length === 0) return true;
  const haystack = normalize(text);
  return words.every((w) => haystack.includes(w));
}

const sameId = (a: string | null | undefined, b: string) => !!a && a.toLowerCase() === b.toLowerCase();

/** A partner customer matches by name (every word) or by its tenant ID / ID pasted whole, as the organizations API does. */
export function customerMatches(o: Pick<OrganizationSummary, "id" | "name" | "partnerCenterTenantId">, query: string): boolean {
  const q = query.trim();
  return matches(o.name, q) || sameId(o.partnerCenterTenantId, q) || sameId(o.id, q);
}

export interface PaletteInput {
  query: string;
  /** Sections the user can open (already filtered by role), with their translated label. */
  sections: { href: string; label: string; console: boolean }[];
  /** Console sections first when the user is in the console. */
  preferConsole: boolean;
  /** Customers from the organizations API (partner managers); null when the user cannot search them. */
  partnerCustomers: OrganizationSummary[] | null;
  ownCompanies: MyOrganization[];
  /** Orders of the selected company and the partner's review queue. */
  orders: Order[];
  queue: Order[];
  subscriptions: Subscription[];
  labels: { companyHint: string; customerHint: string; queueHint: string; sectionConsole: string; sectionPortal: string };
}

/**
 * Groups of results for the palette, in a fixed order (sections, customers, orders, subscriptions), each limited to
 * {@link PALETTE_LIMIT}. Without a query only the sections show, as navigation shortcuts. Records need two characters.
 */
export function paletteResults(input: PaletteInput): PaletteGroup[] {
  const q = input.query.trim();
  const groups: PaletteGroup[] = [];

  const sections = [...input.sections]
    .sort((a, b) => Number(b.console === input.preferConsole) - Number(a.console === input.preferConsole))
    .filter((s) => matches(s.label, q))
    .slice(0, q ? PALETTE_LIMIT + 1 : SECTIONS_WITHOUT_QUERY)
    .map((s) => ({ key: `nav:${s.href}`, label: s.label, hint: s.console ? input.labels.sectionConsole : input.labels.sectionPortal, href: s.href }));
  if (sections.length) groups.push({ kind: "navigation", items: sections });
  if (q.length < 2) return groups;

  const customers: PaletteItem[] = [];
  // The API already filters by name (or a pasted tenant ID), but a stale or unfiltered answer must never list every
  // customer: keep only those that match the query here too.
  for (const o of (input.partnerCustomers ?? []).filter((o) => customerMatches(o, q))) {
    customers.push({ key: `org:${o.id}`, label: o.name, hint: input.labels.customerHint, href: `/portal/admin/organizations?q=${encodeURIComponent(o.name)}` });
  }
  for (const c of input.ownCompanies.filter((c) => matches(c.name, q))) {
    if (!customers.some((x) => x.key === `org:${c.id}`)) customers.push({ key: `company:${c.id}`, label: c.name, hint: input.labels.companyHint, href: "/portal", organizationId: c.id });
  }
  if (customers.length) groups.push({ kind: "customers", items: customers.slice(0, PALETTE_LIMIT) });

  const orderText = (o: Order) => [o.number, ...o.lines.map((l) => l.itemName ?? "")].join(" ");
  const orders: PaletteItem[] = [];
  const seen = new Set<string>();
  // In the console the review queue leads to «Aprobaciones»; the selected company's orders open their detail.
  const sources: [Order[], (o: Order) => PaletteItem][] = [
    [input.preferConsole ? input.queue : input.orders, input.preferConsole ? queueItem : orderItem],
    [input.preferConsole ? input.orders : input.queue, input.preferConsole ? orderItem : queueItem],
  ];
  function orderItem(o: Order): PaletteItem {
    return { key: `order:${o.id}`, label: o.number, hint: o.lines.map((l) => l.itemName).filter(Boolean).slice(0, 2).join(", "), href: `/portal/orders/${o.id}`, organizationId: o.organizationId };
  }
  function queueItem(o: Order): PaletteItem {
    return { key: `order:${o.id}`, label: o.number, hint: input.labels.queueHint, href: "/portal/admin/approvals" };
  }
  for (const [list, toItem] of sources) {
    for (const o of list) {
      if (seen.has(o.id) || !matches(orderText(o), q)) continue;
      seen.add(o.id);
      orders.push(toItem(o));
    }
  }
  if (orders.length) groups.push({ kind: "orders", items: orders.slice(0, PALETTE_LIMIT) });

  const subscriptions = input.subscriptions
    .filter((s) => matches(`${s.friendlyName ?? ""} ${s.offerName ?? ""} ${s.offerId ?? ""}`, q))
    .slice(0, PALETTE_LIMIT)
    .map((s) => ({ key: `sub:${s.id}`, label: s.friendlyName ?? s.offerName ?? s.offerId ?? "—", hint: `${s.quantity} · ${s.status ?? ""}`.trim(), href: "/portal/subscriptions" }));
  if (subscriptions.length) groups.push({ kind: "subscriptions", items: subscriptions });

  return groups;
}
