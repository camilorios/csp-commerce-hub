import { describe, expect, it } from "vitest";
import { categoriesWithItems, commitmentText, countBy, emptyFilters, filterCatalog, priceUnit, splitPrice, toneFor } from "./marketplace";
import type { CatalogItem } from "./types";

const item = (id: string, name: string, price: number | null, overrides: Partial<CatalogItem> = {}): CatalogItem => ({
  id, sku: id.toUpperCase(), name, description: null, categoryId: "cat-a", kind: "Microsoft365License",
  termDuration: "P1Y", billingCycle: "monthly", minQuantity: 1, maxQuantity: 100, badge: null, bestFor: null, highlights: [], isFeatured: false, isQuoteOnly: false, productKey: id,
  price: price === null ? null : ({ unitPriceUsd: price } as CatalogItem["price"]), ...overrides,
});

const items = [
  item("e3", "Microsoft 365 E3", 36),
  item("bp", "Business Premium", 22),
  item("az", "Azure plan", null, { kind: "AzurePlan", categoryId: "cat-b", termDuration: null }),
];

describe("marketplace", () => {
  it("filters by search, category and kind", () => {
    expect(filterCatalog(items, { ...emptyFilters, search: "premium" }).map((i) => i.id)).toEqual(["bp"]);
    expect(filterCatalog(items, { ...emptyFilters, categoryIds: ["cat-b"] }).map((i) => i.id)).toEqual(["az"]);
    expect(filterCatalog(items, { ...emptyFilters, kinds: ["Microsoft365License"] })).toHaveLength(2);
  });

  it("sorts by price with unpriced items last", () => {
    expect(filterCatalog(items, { ...emptyFilters, sort: "price-asc" }).map((i) => i.id)).toEqual(["bp", "e3", "az"]);
    expect(filterCatalog(items, { ...emptyFilters, sort: "name" }).map((i) => i.id)).toEqual(["az", "bp", "e3"]);
  });

  it("splits prices, picks tones and groups categories", () => {
    expect(splitPrice(12.5)).toEqual({ whole: "12", cents: "50" });
    expect(splitPrice(22)).toEqual({ whole: "22", cents: "" });
    expect(toneFor("enterprise")).toBe("tone-2");
    expect(toneFor("custom", 9)).toBe("tone-2");
    const cats = [
      { id: "cat-b", name: "Azure", slug: "azure", sortOrder: 2, group: "Plan" as const },
      { id: "cat-a", name: "Business", slug: "business", sortOrder: 1, group: "Plan" as const },
      { id: "cat-x", name: "Seguridad", slug: "addon-security", sortOrder: 0, group: "AddOn" as const },
      { id: "cat-empty", name: "Education", slug: "education", sortOrder: 0, group: "Plan" as const },
    ];
    expect(categoriesWithItems(cats, items, "Plan").map((c) => c.id)).toEqual(["cat-a", "cat-b"]);
    expect(categoriesWithItems(cats, items, "AddOn")).toEqual([]);
  });

  it("counts and labels", () => {
    expect(countBy(items, (i) => i.categoryId)).toEqual({ "cat-a": 2, "cat-b": 1 });
    expect(priceUnit(items[0])).toBe("por licencia / mes");
    expect(priceUnit({ kind: "Microsoft365License", billingCycle: "annual" })).toBe("por licencia / año");
    expect(priceUnit(items[2])).toBe("/ mes");
    expect(commitmentText("P1M")).toBe("Compromiso mensual");
    expect(commitmentText(null)).toBe("Sin compromiso");
  });
});
