import type { CatalogItemAdmin, CatalogItemKind, CategoryGroup, ProductOffer, UpsertCatalogItem } from "./types";

/** Lowercase kebab-case slug accepted by the API (accents removed). */
export function slugify(text: string): string {
  return text
    .normalize("NFD")
    .replace(/[̀-ͯ]/g, "")
    .toLowerCase()
    .replace(/[^a-z0-9]+/g, "-")
    .replace(/^-+|-+$/g, "");
}

const termText: Record<string, string> = { P1M: "mensual", P1Y: "anual", P3Y: "trienal" };
const cycleText: Record<string, string> = { monthly: "pago mensual", annual: "pago anual", triennial: "pago trienal" };

export function offerLabel(o: ProductOffer): string {
  const term = o.termDuration ? termText[o.termDuration] ?? o.termDuration : "sin término";
  const cycle = o.billingCycle ? cycleText[o.billingCycle] ?? o.billingCycle : "";
  return `${o.skuTitle ?? o.skuId} · ${term}${cycle ? ` · ${cycle}` : ""}${o.isTrial ? " · prueba" : ""}`;
}

/** Internal SKU suggestion; unique per product/SKU/term/billing combination. */
export function suggestSku(productId: string, o: ProductOffer): string {
  return [productId, o.skuId, o.termDuration ?? "NT", o.billingCycle ?? "NA"].join("-").toUpperCase().slice(0, 64);
}

export function kindFor(productType: string | null | undefined): CatalogItemKind {
  if (productType === "Azure") return "AzurePlan";
  if (productType?.startsWith("Software")) return "Software";
  return "Microsoft365License";
}

export interface ItemDraft {
  categoryId: string;
  name: string;
  sku: string;
  costUsd: string;
  marginPercent: string;
  publish: boolean;
}

/** Builds the API payload for a new catalog item from a chosen Partner Center offer. */
export function buildItemFromOffer(productId: string, productType: string | null, offer: ProductOffer, draft: ItemDraft): UpsertCatalogItem {
  return {
    sku: draft.sku.trim(),
    name: draft.name.trim(),
    description: null,
    categoryId: draft.categoryId,
    kind: kindFor(productType),
    termDuration: offer.termDuration,
    billingCycle: offer.billingCycle,
    costUsd: Number(draft.costUsd),
    defaultMarginPercent: Number(draft.marginPercent),
    minQuantity: Math.max(1, offer.minimumQuantity),
    maxQuantity: Math.max(offer.minimumQuantity, offer.maximumQuantity),
    isPublished: draft.publish,
    partnerCenterProductId: productId,
    partnerCenterSkuId: offer.skuId,
    partnerCenterAvailabilityId: offer.availabilityId,
  };
}

/** Same item with publication toggled; keeps the concurrency stamp so stale edits are rejected. */
export function withPublication(item: CatalogItemAdmin, isPublished: boolean): UpsertCatalogItem {
  return {
    sku: item.sku,
    name: item.name,
    description: item.description,
    categoryId: item.categoryId,
    kind: item.kind,
    termDuration: item.termDuration,
    billingCycle: item.billingCycle,
    costUsd: item.costUsd,
    defaultMarginPercent: item.defaultMarginPercent,
    minQuantity: item.minQuantity,
    maxQuantity: item.maxQuantity,
    isPublished,
    partnerCenterProductId: item.partnerCenterProductId,
    partnerCenterSkuId: item.partnerCenterSkuId,
    partnerCenterAvailabilityId: item.partnerCenterAvailabilityId,
    concurrencyStamp: item.concurrencyStamp,
    fixedListPriceUsd: item.fixedListPriceUsd,
    publishToAllCustomers: item.publishToAllCustomers,
    badge: item.badge,
    bestFor: item.bestFor,
    highlights: item.highlights,
    isFeatured: item.isFeatured,
  };
}

/** Customer price for a cost, margin and optional fixed price, rounded like the API. */
export function listPrice(costUsd: number, marginPercent: number, fixedUsd: number | null): number {
  const raw = fixedUsd ?? costUsd * (1 + marginPercent / 100);
  return Math.round(raw * 100) / 100;
}

/** Margin actually earned at a given price, in percent of cost (null when cost is zero). */
export function effectiveMargin(costUsd: number, priceUsd: number): number | null {
  return costUsd > 0 ? Math.round(((priceUsd - costUsd) / costUsd) * 1000) / 10 : null;
}

/** Standard Microsoft 365 families and add-on groups, for one-click category setup. */
export const recommendedCategories: { name: string; slug: string; group: CategoryGroup }[] = [
  { name: "Business", slug: "business", group: "Plan" },
  { name: "Enterprise", slug: "enterprise", group: "Plan" },
  { name: "Frontline", slug: "frontline", group: "Plan" },
  { name: "Office 365", slug: "office-365", group: "Plan" },
  { name: "Apps Only", slug: "apps-only", group: "Plan" },
  { name: "Education", slug: "education", group: "Plan" },
  { name: "Nonprofit", slug: "nonprofit", group: "Plan" },
  { name: "Government", slug: "government", group: "Plan" },
  { name: "Azure", slug: "azure", group: "Plan" },
  { name: "Seguridad", slug: "addon-security", group: "AddOn" },
  { name: "Cumplimiento", slug: "addon-compliance", group: "AddOn" },
  { name: "Comunicaciones", slug: "addon-comms", group: "AddOn" },
  { name: "IA y analítica", slug: "addon-ai", group: "AddOn" },
  { name: "Dispositivos y productividad", slug: "addon-device", group: "AddOn" },
];

const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
export const isGuid = (value: string) => GUID.test(value.trim());

export const offerKey = (o: ProductOffer) => `${o.availabilityId}|${o.termDuration}|${o.billingCycle}`;

/** Identity of a sellable offer in our catalog: product, SKU, term and billing cycle. */
export const offerIdentity = (productId: string | null, skuId: string | null, term: string | null, billing: string | null) =>
  [productId ?? "", skuId ?? "", term ?? "", billing ?? ""].join("|");

/**
 * Offers not yet in our catalog, best first: paid before trial, then annual commitment billed monthly
 * (the usual NCE choice), then monthly commitment. Note: an offer's own catalogItemId is Partner Center's
 * identifier, not ours, so existing items are matched by product, SKU, term and billing.
 */
export function importableOffers(productId: string, offers: ProductOffer[], existing: Set<string> = new Set()): ProductOffer[] {
  const rank = (o: ProductOffer) =>
    (o.isTrial ? 10 : 0) + (o.termDuration === "P1Y" && o.billingCycle === "monthly" ? 0 : o.termDuration === "P1M" ? 1 : 2);
  return offers
    .filter((o) => !existing.has(offerIdentity(productId, o.skuId, o.termDuration, o.billingCycle)))
    .sort((a, b) => rank(a) - rank(b));
}

/** Partner Center offer matching a price-list row (SKU, term and billing cycle), preferring non-trial. */
export function matchOffer(offers: ProductOffer[], skuId: string, term: string | null, billing: string | null): ProductOffer | undefined {
  return offers.filter((o) => o.skuId === skuId && o.termDuration === term && o.billingCycle === billing).sort((a, b) => Number(a.isTrial) - Number(b.isTrial))[0];
}
