import type { CatalogItem } from "./types";
import { groupVariants, type ProductGroup } from "./variants";

/** CSPHUB-UI Fase 2 · Nueva venta: the four steps of the console's purchase wizard, in order. */
export const saleSteps = ["customer", "product", "quantity", "review"] as const;
export type SaleStep = (typeof saleSteps)[number];

/** What the wizard has chosen so far (ids only; the catalog and the draft order come from the API). */
export interface SaleSelection {
  organizationId: string | null;
  productKey: string | null;
  term: string | null;
  itemId: string | null;
  quantity: number | null;
}

export const emptySelection: SaleSelection = { organizationId: null, productKey: null, term: null, itemId: null, quantity: null };

/** Products the wizard can sell: published, priced items (quote-only services are requested from the marketplace instead). */
export function sellableGroups(items: CatalogItem[]): ProductGroup[] {
  return groupVariants(items.filter((i) => !i.isQuoteOnly && (i.price != null || i.pricingModel === "PercentOfStatement")));
}

const termOrder = ["P1M", "P1Y", "P3Y"];
const cycleOrder = ["monthly", "annual", "triennial", "none"];
const byOrder = (order: string[]) => (a: string, b: string) =>
  (order.indexOf(a) === -1 ? 99 : order.indexOf(a)) - (order.indexOf(b) === -1 ? 99 : order.indexOf(b));

/** The commitment terms («plan») a product offers, shortest first; "" for an item without a term. */
export function termsOf(group: ProductGroup): string[] {
  return [...new Set(group.variants.map((v) => v.termDuration ?? ""))].sort(byOrder(termOrder));
}

/** The billing frequencies offered for one term of a product, monthly first. */
export function cyclesOf(group: ProductGroup, term: string): CatalogItem[] {
  return group.variants.filter((v) => (v.termDuration ?? "") === term)
    .sort((a, b) => byOrder(cycleOrder)(a.billingCycle ?? "none", b.billingCycle ?? "none"));
}

/** Default plan of a product: its primary variant's term (annual billed monthly when offered). */
export function defaultTerm(group: ProductGroup): string {
  return group.primary.termDuration ?? "";
}

export type BlockedReason = "customer" | "product" | "term" | "cycle" | "quantity" | "quantityRange";

/**
 * Why the wizard cannot leave a step yet (a message key of `newSale.blocked`), or null when it can. A disabled «Continuar»
 * always says why (CSPHUB-UI rule).
 */
export function blockedReason(step: SaleStep, s: SaleSelection, item: CatalogItem | null): BlockedReason | null {
  switch (step) {
    case "customer":
      return s.organizationId ? null : "customer";
    case "product":
      if (!s.productKey) return "product";
      return s.term == null ? "term" : null;
    case "quantity":
      if (!item) return "cycle";
      if (item.pricingModel === "PercentOfStatement") return null;
      if (s.quantity == null) return "quantity";
      return s.quantity < item.minQuantity || s.quantity > item.maxQuantity ? "quantityRange" : null;
    case "review":
      return null;
  }
}

/** Estimated charge of the chosen line per billing period (null for a percentage plan or an unpriced item). */
export function lineEstimate(item: CatalogItem | null, quantity: number | null): number | null {
  if (!item?.price || item.pricingModel === "PercentOfStatement" || quantity == null) return null;
  return Math.round(item.price.unitPriceUsd * quantity * 100) / 100;
}
