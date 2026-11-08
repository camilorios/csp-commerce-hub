import { searchCatalog } from "./search";
import type { CatalogItem, CatalogItemKind, Category } from "./types";

export const kindInfo: Record<CatalogItemKind, { label: string; short: string; tone: string }> = {
  Microsoft365License: { label: "Microsoft 365 y licencias", short: "365", tone: "kind-m365" },
  AzurePlan: { label: "Azure", short: "Az", tone: "kind-azure" },
  AzureReservation: { label: "Reservas de Azure", short: "RI", tone: "kind-azure" },
  Software: { label: "Software", short: "SW", tone: "kind-software" },
  ManagedService: { label: "Servicios administrados", short: "MS", tone: "kind-software" },
};

/** "relevance" orders by how well each item matches the search (best first), then by price. */
export type SortKey = "relevance" | "name" | "price-asc" | "price-desc";

export interface MarketFilters {
  search: string;
  categoryIds: string[];
  kinds: CatalogItemKind[];
  sort: SortKey;
}

export const emptyFilters: MarketFilters = { search: "", categoryIds: [], kinds: [], sort: "name" };

/** Client-side filtering over the organization's published catalog; the search is tolerant (lib/search.ts, UX-09). */
export function filterCatalog(items: CatalogItem[], f: MarketFilters): CatalogItem[] {
  const matches = searchCatalog(items, f.search);
  const relevance = new Map(matches.map((m) => [m.item.id, m.score]));
  const result = matches.map((m) => m.item).filter((i) =>
    (f.categoryIds.length === 0 || f.categoryIds.includes(i.categoryId)) &&
    (f.kinds.length === 0 || f.kinds.includes(i.kind)));
  const price = (i: CatalogItem) => i.price?.unitPriceUsd ?? Number.MAX_VALUE;
  const byPrice = (a: CatalogItem, b: CatalogItem) => price(a) - price(b);
  return result.sort((a, b) =>
    f.sort === "relevance" ? relevance.get(a.id)! - relevance.get(b.id)! || byPrice(a, b)
      : f.sort === "price-asc" ? byPrice(a, b) : f.sort === "price-desc" ? price(b) - price(a) : a.name.localeCompare(b.name, "es"));
}

export function countBy<T, K extends string>(items: T[], key: (item: T) => K): Record<K, number> {
  return items.reduce((acc, item) => {
    const k = key(item);
    acc[k] = (acc[k] ?? 0) + 1;
    return acc;
  }, {} as Record<K, number>);
}

/** "por licencia / mes", "por licencia / año" from term and billing cycle. */
export function priceUnit(i: Pick<CatalogItem, "billingCycle" | "kind">): string {
  const per = i.kind === "AzurePlan" ? "" : "licencia";
  const period = i.billingCycle === "annual" ? "año" : i.billingCycle === "triennial" ? "3 años" : "mes";
  return per ? `por ${per} / ${period}` : `/ ${period}`;
}

export function commitmentText(term: string | null): string {
  return term === "P1M" ? "Compromiso mensual" : term === "P1Y" ? "Compromiso anual" : term === "P3Y" ? "Compromiso de 3 años" : "Sin compromiso";
}

// Known category slugs get a stable color; anything else cycles through the palette.
const knownTones: Record<string, number> = {
  business: 1, enterprise: 2, frontline: 3, "office-365": 4, "apps-only": 5, education: 6, nonprofit: 3, government: 5,
  developer: 2, azure: 1, "servicios-administrados": 7, "addon-security": 7, "addon-compliance": 8, "addon-comms": 4, "addon-ai": 8, "addon-device": 5,
};

export function toneFor(slug: string | undefined, index = 0): string {
  return `tone-${(slug && knownTones[slug]) || (index % 8) + 1}`;
}

/** Splits 12.5 into { whole: "12", cents: "50" } for the large price display; cents is empty for whole amounts. */
export function splitPrice(usd: number): { whole: string; cents: string } {
  const [whole, cents] = usd.toFixed(2).split(".");
  return { whole: Number(whole).toLocaleString("en-US"), cents: cents === "00" ? "" : cents };
}

/** Categories of one group, in display order, keeping only those with at least one item. */
export function categoriesWithItems(categories: Category[], items: CatalogItem[], group: Category["group"]): Category[] {
  const used = new Set(items.map((i) => i.categoryId));
  return categories.filter((c) => c.group === group && used.has(c.id)).sort((a, b) => a.sortOrder - b.sortOrder || a.name.localeCompare(b.name, "es"));
}
