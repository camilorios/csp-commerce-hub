import type { CatalogItem, UpsertUseCase, UseCase, UseCaseAdmin, UseCaseItem, UseCaseItemRole, UseCaseTier } from "./types";

/**
 * Use-case recommendations come from the API (Diagnóstico 4.4): the partner edits them in the console and each license
 * is matched to the catalog by identity (catalog item or Partner Center product and SKU), never by name.
 */

export function tierFor(useCase: UseCase, users: number): UseCaseTier {
  return useCase.tiers.find((t) => users >= t.minUsers && (t.maxUsers === null || users <= t.maxUsers)) ?? useCase.tiers[useCase.tiers.length - 1];
}

/**
 * The catalog item to offer for a recommended license: the first of the IDs the API matched (best variant first) that
 * is in the customer's catalog. No ID, no item: an unlinked license is offered through the quote instead.
 */
export function resolveItem(items: CatalogItem[], license: UseCaseItem): CatalogItem | undefined {
  for (const id of license.catalogItemIds) {
    const item = items.find((i) => i.id === id);
    if (item) return item;
  }
  return undefined;
}

/** Plain-text summary of a recommendation, sent with the professional-services quote request. */
export function quoteDetails(useCase: UseCase, tier: UseCaseTier, users: number, notes: string): string {
  const lines = [
    `Caso de uso: ${useCase.title}`,
    `Usuarios: ${users} (${tier.label})`,
    `Licencias recomendadas: ${tier.base.map((l) => l.licenseName).join(" o ")}`,
    ...(tier.addOns.length ? [`Complementos: ${tier.addOns.map((l) => l.licenseName).join(", ")}`] : []),
    `Servicio: ${useCase.service}`,
  ];
  return notes.trim() ? [...lines, "", notes.trim()].join("\n") : lines.join("\n");
}

// ---- Partner console editor -------------------------------------------------------------------------------------

export interface DraftItem {
  role: UseCaseItemRole;
  licenseName: string;
  why: string;
  catalogItemId: string;
  partnerCenterProductId: string;
  partnerCenterSkuId: string;
}

export interface DraftTier {
  minUsers: string;
  maxUsers: string;
  label: string;
  items: DraftItem[];
}

/** Editable form state; numbers stay as text while typing. */
export interface UseCaseDraft {
  slug: string;
  title: string;
  summary: string;
  outcomes: string;
  service: string;
  sortOrder: string;
  isPublished: boolean;
  tiers: DraftTier[];
}

export const emptyItem = (role: UseCaseItemRole = "Base"): DraftItem => ({
  role, licenseName: "", why: "", catalogItemId: "", partnerCenterProductId: "", partnerCenterSkuId: "",
});

export const emptyTier = (): DraftTier => ({ minUsers: "1", maxUsers: "", label: "Cualquier tamaño", items: [emptyItem()] });

export const emptyDraft = (): UseCaseDraft => ({
  slug: "", title: "", summary: "", outcomes: "", service: "", sortOrder: "0", isPublished: true, tiers: [emptyTier()],
});

export function toDraft(u: UseCaseAdmin): UseCaseDraft {
  return {
    slug: u.slug,
    title: u.title,
    summary: u.summary,
    outcomes: u.outcomes.join("\n"),
    service: u.service,
    sortOrder: String(u.sortOrder),
    isPublished: u.isPublished,
    tiers: u.tiers.map((t) => ({
      minUsers: String(t.minUsers),
      maxUsers: t.maxUsers === null ? "" : String(t.maxUsers),
      label: t.label,
      items: t.items.map((i) => ({
        role: i.role,
        licenseName: i.licenseName,
        why: i.why,
        catalogItemId: i.catalogItemId ?? "",
        partnerCenterProductId: i.partnerCenterProductId ?? "",
        partnerCenterSkuId: i.partnerCenterSkuId ?? "",
      })),
    })),
  };
}

const orNull = (s: string) => (s.trim() ? s.trim() : null);

/** Problems the form can show before saving; the API validates again. */
export function draftErrors(d: UseCaseDraft): string[] {
  const errors: string[] = [];
  if (!/^[a-z0-9]+(-[a-z0-9]+)*$/.test(d.slug.trim())) errors.push("El identificador usa minúsculas, números y guiones.");
  if (d.title.trim().length < 3) errors.push("Escribe un título.");
  if (d.summary.trim().length < 3) errors.push("Escribe un resumen.");
  if (d.service.trim().length < 3) errors.push("Describe el servicio profesional.");
  if (d.tiers.length === 0) errors.push("Agrega al menos un rango de usuarios.");
  d.tiers.forEach((t, i) => {
    const min = Number(t.minUsers);
    const max = t.maxUsers.trim() ? Number(t.maxUsers) : null;
    if (!Number.isInteger(min) || min < 1 || (max !== null && (!Number.isInteger(max) || max < min))) errors.push(`Rango ${i + 1}: revisa el mínimo y el máximo de usuarios.`);
    if (!t.items.some((x) => x.role === "Base")) errors.push(`Rango ${i + 1}: necesita al menos una licencia base.`);
    if (t.items.some((x) => x.licenseName.trim().length < 2)) errors.push(`Rango ${i + 1}: cada licencia necesita un nombre.`);
    if (t.items.some((x) => !x.partnerCenterProductId.trim() !== !x.partnerCenterSkuId.trim())) errors.push(`Rango ${i + 1}: indica producto y SKU de Partner Center juntos.`);
  });
  return errors;
}

export function toRequest(d: UseCaseDraft, concurrencyStamp?: string): UpsertUseCase {
  return {
    slug: d.slug.trim(),
    title: d.title.trim(),
    summary: d.summary.trim(),
    outcomes: d.outcomes.split("\n").map((o) => o.trim()).filter(Boolean),
    service: d.service.trim(),
    sortOrder: Number(d.sortOrder) || 0,
    isPublished: d.isPublished,
    concurrencyStamp: concurrencyStamp ?? null,
    tiers: d.tiers.map((t) => ({
      minUsers: Number(t.minUsers),
      maxUsers: t.maxUsers.trim() ? Number(t.maxUsers) : null,
      label: t.label.trim(),
      items: t.items.map((i) => ({
        role: i.role,
        licenseName: i.licenseName.trim(),
        why: i.why.trim(),
        catalogItemId: orNull(i.catalogItemId),
        partnerCenterProductId: orNull(i.partnerCenterProductId),
        partnerCenterSkuId: orNull(i.partnerCenterSkuId),
      })),
    })),
  };
}

/** Licenses that match nothing in the catalog: the customer cannot buy them from the recommendation. */
export function unlinkedCount(u: UseCaseAdmin): number {
  return u.tiers.reduce((n, t) => n + t.items.filter((i) => i.matchCount === 0).length, 0);
}
