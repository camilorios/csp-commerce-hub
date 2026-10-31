import type { CatalogItem } from "./types";

/** One product with its sellable variants (term and billing cycle), shown as a single card (Diagnóstico UX-02). */
export interface ProductGroup {
  key: string;
  variants: CatalogItem[];
  /** Variant shown first: annual commitment billed monthly when available (the usual NCE choice). */
  primary: CatalogItem;
}

const cycleMonths: Record<string, number> = { monthly: 1, annual: 12, triennial: 36 };
const rank = (i: CatalogItem) =>
  i.termDuration === "P1Y" && i.billingCycle === "monthly" ? 0 : i.termDuration === "P1M" ? 1 : i.termDuration === "P1Y" ? 2 : 3;

export function groupVariants(items: CatalogItem[]): ProductGroup[] {
  const groups = new Map<string, CatalogItem[]>();
  for (const item of items) groups.set(item.productKey, [...(groups.get(item.productKey) ?? []), item]);
  return [...groups.entries()].map(([key, variants]) => {
    const sorted = [...variants].sort((a, b) => rank(a) - rank(b));
    return { key, variants: sorted, primary: sorted[0] };
  });
}

export function variantLabel(i: Pick<CatalogItem, "termDuration" | "billingCycle">): string {
  const term = i.termDuration === "P1M" ? "Mensual" : i.termDuration === "P1Y" ? "Anual" : i.termDuration === "P3Y" ? "Trienal" : "Sin compromiso";
  if (i.termDuration === "P1M" || !i.billingCycle || i.billingCycle === "none") return term;
  return `${term} · pago ${i.billingCycle === "monthly" ? "mensual" : i.billingCycle === "annual" ? "anual" : "trienal"}`;
}

/** Price per user per month, whatever the billing cycle (null when unpriced or one-time). */
export function monthlyEquivalent(i: CatalogItem): number | null {
  const months = cycleMonths[i.billingCycle ?? ""];
  return i.price && months ? Math.round((i.price.unitPriceUsd / months) * 100) / 100 : null;
}

/** Savings of a variant against the month-to-month price of the same product, in whole percent (null if none). */
export function savingsPercent(variant: CatalogItem, group: ProductGroup): number | null {
  const flexible = group.variants.find((v) => v.termDuration === "P1M");
  const base = flexible && monthlyEquivalent(flexible);
  const own = monthlyEquivalent(variant);
  if (!base || own === null || variant === flexible) return null;
  const pct = Math.round((1 - own / base) * 100);
  return pct > 0 ? pct : null;
}

/** Highlights of several products as comparison rows: each feature and which products include it (Diagnóstico UX-03). */
export function comparisonRows(products: CatalogItem[]): { feature: string; included: boolean[] }[] {
  const features: string[] = [];
  for (const p of products) for (const h of p.highlights) if (!features.includes(h)) features.push(h);
  return features.map((feature) => ({ feature, included: products.map((p) => p.highlights.includes(feature)) }));
}

export const MAX_COMPARE = 3;

/** Toggles a product in the comparison list, keeping at most three. */
export function toggleCompare(list: string[], key: string): string[] {
  if (list.includes(key)) return list.filter((k) => k !== key);
  return list.length >= MAX_COMPARE ? list : [...list, key];
}
