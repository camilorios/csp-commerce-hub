import type { ServiceLine } from "./managedServices";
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
    isQuoteOnly: item.isQuoteOnly,
    pricingModel: item.pricingModel,
    serviceLine: item.serviceLine,
    percentOfStatement: item.percentOfStatement,
    percentBase: item.percentBase,
  };
}

/**
 * Managed-services template (MANAGED-01): one category and six editable draft plans, Business 10 %, Enterprise 15 % and
 * VIP 25 % of the monthly statement of account, for Microsoft 365 (the licensing tenant) and for Microsoft Azure. Same
 * plans as the API's ManagedServicePlans.Templates.
 */
export const managedServicesTemplate = {
  category: { name: "Servicios administrados", slug: "servicios-administrados", group: "Plan" as CategoryGroup },
  plans: [
    {
      sku: "MS-M365-BUSINESS", name: "Business", serviceLine: "Microsoft365" as ServiceLine, percent: 10, badge: null, bestFor: "Administración esencial de tu tenant de Microsoft 365",
      highlights: ["Altas, bajas y cambios de licencias", "Gestión de usuarios, grupos y buzones", "Soporte 8x5 por portal y correo", "Reporte mensual de licenciamiento"],
    },
    {
      sku: "MS-M365-ENTERPRISE", name: "Enterprise", serviceLine: "Microsoft365" as ServiceLine, percent: 15, badge: "Popular", bestFor: "Tenant con más usuarios, seguridad y cumplimiento",
      highlights: ["Todo lo de Business", "Soporte 24/7 (N1/N2)", "Políticas de seguridad y cumplimiento del tenant", "Optimización de licencias y costos", "Revisiones trimestrales"],
    },
    {
      sku: "MS-M365-VIP", name: "VIP", serviceLine: "Microsoft365" as ServiceLine, percent: 25, badge: null, bestFor: "Atención dedicada y prioritaria para tu tenant",
      highlights: ["Todo lo de Enterprise", "Gerente de cuenta dedicado", "Soporte prioritario 24/7 (N1/N2/N3)", "Gobierno avanzado: Entra ID, Intune y Defender", "SLA y reportes a la medida"],
    },
    {
      sku: "MS-AZURE-BUSINESS", name: "Business", serviceLine: "Azure" as ServiceLine, percent: 10, badge: null, bestFor: "Operación esencial de tus servicios de Azure",
      highlights: ["Monitoreo de recursos y alertas", "Gestión de suscripciones y accesos (RBAC)", "Soporte 8x5 por portal y correo", "Reporte mensual de consumo"],
    },
    {
      sku: "MS-AZURE-ENTERPRISE", name: "Enterprise", serviceLine: "Azure" as ServiceLine, percent: 15, badge: "Popular", bestFor: "Cargas productivas con respaldo y optimización de costos",
      highlights: ["Todo lo de Business", "Soporte 24/7 (N1/N2)", "Respaldo y recuperación", "Optimización de costos (FinOps)", "Revisiones trimestrales de arquitectura"],
    },
    {
      sku: "MS-AZURE-VIP", name: "VIP", serviceLine: "Azure" as ServiceLine, percent: 25, badge: null, bestFor: "Atención dedicada para tus cargas críticas en Azure",
      highlights: ["Todo lo de Enterprise", "Arquitecto de nube dedicado", "Soporte prioritario 24/7 (N1/N2/N3)", "Seguridad y cumplimiento (Defender for Cloud)", "SLA y reportes a la medida"],
    },
  ],
};

/** Payload for one template plan as an unpublished managed-service item, priced as a percentage of the statement. */
export function managedServiceItem(plan: (typeof managedServicesTemplate.plans)[number], categoryId: string): UpsertCatalogItem {
  return {
    sku: plan.sku, name: plan.name, description: null, categoryId, kind: "ManagedService", termDuration: null, billingCycle: "monthly",
    costUsd: 0, defaultMarginPercent: 0, minQuantity: 1, maxQuantity: 1, isPublished: false,
    partnerCenterProductId: null, partnerCenterSkuId: null, partnerCenterAvailabilityId: null,
    fixedListPriceUsd: null, badge: plan.badge, bestFor: plan.bestFor, highlights: plan.highlights, isFeatured: false, isQuoteOnly: false,
    pricingModel: "PercentOfStatement", serviceLine: plan.serviceLine, percentOfStatement: plan.percent, percentBase: null,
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
