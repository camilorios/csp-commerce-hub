import { translator } from "../test/intl";
import { describe, expect, it } from "vitest";
import type { CatalogItem, UseCase, UseCaseAdmin } from "./types";
import { draftErrors, emptyDraft, quoteDetails, resolveItem, tierFor, toDraft, toRequest, unlinkedCount } from "./useCases";

const item = (id: string, name: string): CatalogItem => ({
  id, sku: id, name, description: null, categoryId: "c", kind: "Microsoft365License", termDuration: "P1Y", billingCycle: "monthly",
  minQuantity: 1, maxQuantity: 300,
  price: { unitPriceUsd: 22, localCurrency: null, unitPriceLocal: null, exchangeRate: null, exchangeRateDate: null },
  badge: null, bestFor: null, highlights: [], isFeatured: false, isQuoteOnly: false, productKey: id,
});

const devices: UseCase = {
  id: "u1", slug: "device-management", title: "Gestión de dispositivos", summary: "s", outcomes: ["a"], service: "Intune",
  tiers: [
    { id: "t1", minUsers: 1, maxUsers: 300, label: "Hasta 300 usuarios",
      base: [{ id: "i1", licenseName: "Microsoft 365 Business Premium", why: "w", catalogItemIds: ["gone", "bp-m", "bp-y"] }], addOns: [] },
    { id: "t2", minUsers: 301, maxUsers: null, label: "Más de 300 usuarios",
      base: [{ id: "i2", licenseName: "Microsoft 365 E3", why: "w", catalogItemIds: [] }, { id: "i3", licenseName: "Microsoft 365 E5", why: "w", catalogItemIds: [] }],
      addOns: [{ id: "i4", licenseName: "Intune Suite", why: "w", catalogItemIds: [] }] },
  ],
};

describe("use cases from the API", () => {
  it("switches tier at 300 users", () => {
    expect(tierFor(devices, 300).label).toBe("Hasta 300 usuarios");
    expect(tierFor(devices, 301).base.map((l) => l.licenseName)).toEqual(["Microsoft 365 E3", "Microsoft 365 E5"]);
  });

  it("matches by ID in the API's order, not by name", () => {
    // A renamed item still matches; a same-named item with another ID does not.
    const items = [item("bp-y", "Nombre nuevo"), item("bp-m", "Otro"), item("x", "Microsoft 365 Business Premium")];
    expect(resolveItem(items, devices.tiers[0].base[0])?.id).toBe("bp-m");
    expect(resolveItem(items, devices.tiers[1].base[0])).toBeUndefined();
  });

  it("summarizes the recommendation for the quote", () => {
    const es = translator("es");
    const text = quoteDetails(devices, tierFor(devices, 500), 500, "Tenemos 3 sedes", (key, values) => es(`solutions.quoteDetails.${key}`, values));
    expect(text).toContain("Usuarios: 500 (Más de 300 usuarios)");
    expect(text).toContain("Licencias recomendadas: Microsoft 365 E3 o Microsoft 365 E5");
    expect(text).toContain("Complementos: Intune Suite");
    expect(text.endsWith("Tenemos 3 sedes")).toBe(true);
  });
});

describe("use case editor", () => {
  const admin: UseCaseAdmin = {
    id: "u1", slug: "copilot", title: "Copilot", summary: "Productividad con IA", outcomes: ["Resúmenes", "Borradores"], service: "Piloto", sortOrder: 3,
    isPublished: true, concurrencyStamp: "stamp",
    tiers: [{ minUsers: 1, maxUsers: null, label: "Todos", items: [
      { role: "Base", licenseName: "Microsoft 365 E3", why: "Base", catalogItemId: "c1", catalogItemName: "E3", partnerCenterProductId: null, partnerCenterSkuId: null, matchCount: 1 },
      { role: "AddOn", licenseName: "Microsoft 365 Copilot", why: "Add-on", catalogItemId: null, catalogItemName: null, partnerCenterProductId: "CFQ7", partnerCenterSkuId: "0001", matchCount: 0 },
    ] }],
  };

  it("round-trips an existing use case into the request", () => {
    const request = toRequest(toDraft(admin), admin.concurrencyStamp);
    expect(request).toMatchObject({ slug: "copilot", outcomes: ["Resúmenes", "Borradores"], sortOrder: 3, concurrencyStamp: "stamp" });
    expect(request.tiers![0]).toMatchObject({ minUsers: 1, maxUsers: null });
    expect(request.tiers![0].items![0]).toMatchObject({ catalogItemId: "c1", partnerCenterProductId: null });
    expect(request.tiers![0].items![1]).toMatchObject({ catalogItemId: null, partnerCenterProductId: "CFQ7", partnerCenterSkuId: "0001" });
    expect(draftErrors(toDraft(admin))).toEqual([]);
    expect(unlinkedCount(admin)).toBe(1);
  });

  it("explains what is missing before saving", () => {
    const d = emptyDraft();
    d.slug = "Mal Slug";
    d.tiers[0].items[0].role = "AddOn";
    d.tiers[0].items[0].partnerCenterProductId = "CFQ7";
    const errors = draftErrors(d);
    expect(errors).toContainEqual({ key: "slug" });
    expect(errors).toContainEqual({ key: "tierBase", tier: 1 });
    expect(errors).toContainEqual({ key: "tierPartnerCenter", tier: 1 });
    const es = translator("es");
    expect(es("useCaseEditor.errors.tierBase", { tier: 1 })).toBe("Rango 1: necesita al menos una licencia base.");
    expect(translator("en")("useCaseEditor.errors.tierPartnerCenter", { tier: 2 })).toBe("Tier 2: enter the Partner Center product and SKU together.");
  });
});
