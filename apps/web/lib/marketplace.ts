import type { CatalogItem, CatalogItemKind } from "./types";

export const kindInfo: Record<CatalogItemKind, { label: string; short: string; tone: string }> = {
  Microsoft365License: { label: "Microsoft 365 y licencias", short: "365", tone: "kind-m365" },
  AzurePlan: { label: "Azure", short: "Az", tone: "kind-azure" },
  AzureReservation: { label: "Reservas de Azure", short: "RI", tone: "kind-azure" },
  Software: { label: "Software", short: "SW", tone: "kind-software" },
};

export type SortKey = "name" | "price-asc" | "price-desc";

export interface MarketFilters {
  search: string;
  categoryIds: string[];
  kinds: CatalogItemKind[];
  sort: SortKey;
}

export const emptyFilters: MarketFilters = { search: "", categoryIds: [], kinds: [], sort: "name" };

/** Client-side filtering over the organization's published catalog. */
export function filterCatalog(items: CatalogItem[], f: MarketFilters): CatalogItem[] {
  const term = f.search.trim().toLowerCase();
  const result = items.filter((i) =>
    (!term || i.name.toLowerCase().includes(term) || i.sku.toLowerCase().includes(term) || (i.description ?? "").toLowerCase().includes(term)) &&
    (f.categoryIds.length === 0 || f.categoryIds.includes(i.categoryId)) &&
    (f.kinds.length === 0 || f.kinds.includes(i.kind)));
  const price = (i: CatalogItem) => i.price?.unitPriceUsd ?? Number.MAX_VALUE;
  return result.sort((a, b) =>
    f.sort === "price-asc" ? price(a) - price(b) : f.sort === "price-desc" ? price(b) - price(a) : a.name.localeCompare(b.name, "es"));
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
