import { describe, expect, it } from "vitest";
import { emptyFilters, filterCatalog } from "./marketplace";
import { normalize, searchCatalog } from "./search";
import type { CatalogItem } from "./types";

const item = (id: string, name: string, price: number, overrides: Partial<CatalogItem> = {}): CatalogItem => ({
  id, sku: id.toUpperCase(), name, description: null, categoryId: "cat-a", kind: "Microsoft365License",
  termDuration: "P1Y", billingCycle: "monthly", minQuantity: 1, maxQuantity: 100, badge: null, bestFor: null, highlights: [],
  isFeatured: false, isQuoteOnly: false, productKey: id, price: { unitPriceUsd: price } as CatalogItem["price"], ...overrides,
});

const catalog = [
  item("bb", "Microsoft 365 Business Basic", 6),
  item("bs", "Microsoft 365 Business Standard", 12.5),
  item("bp", "Microsoft 365 Business Premium", 22),
  item("e3", "Microsoft 365 E3 (no Teams)", 33.75),
  item("e5", "Microsoft 365 E5 (no Teams)", 54.75),
  item("o365e3", "Office 365 E3", 20.75),
  item("apps", "Microsoft 365 Apps for business", 8.25, { highlights: ["Word, Excel y PowerPoint de escritorio"] }),
  item("teams", "Microsoft Teams Essentials", 4),
  item("tent", "Microsoft Teams Enterprise", 5.25),
  item("copilot", "Microsoft 365 Copilot", 30),
  item("exo", "Exchange Online (Plan 1)", 4, { description: "Correo empresarial con buzón de 50 GB." }),
  item("vis", "Visio Plan 2 Básico", 15),
];

const ids = (query: string) => searchCatalog(catalog, query).map((r) => r.item.id);

describe("tolerant search (UX-09)", () => {
  it("normalizes accents, case and punctuation", () => {
    expect(normalize("  Microsoft 365 Básico (sin Teams) ")).toBe("microsoft 365 basico sin teams");
    expect(ids("BASICO")).toContain("vis");
    expect(ids("básico")).toEqual(ids("basico"));
  });

  it("maps common words to Microsoft product names", () => {
    expect(ids("teams")[0]).toBe("teams");
    expect(ids("correo")).toEqual(["exo"]);
    expect(ids("office").sort()).toEqual(["apps", "bs", "o365e3"]);
    expect(ids("copilot")).toEqual(["copilot"]);
  });

  it("matches short codes exactly so E5 never finds E3", () => {
    expect(ids("e5")).toEqual(["e5"]);
    expect(ids("E3").sort()).toEqual(["e3", "o365e3"]);
  });

  it("forgives small typos in longer words", () => {
    expect(ids("copilt")).toEqual(["copilot"]);
    expect(ids("bussiness premum")[0]).toBe("bp");
    expect(ids("standar")[0]).toBe("bs");
  });

  it("requires every word to match", () => {
    expect(ids("e3 office")).toEqual(["o365e3"]);
    expect(ids("teams xyzzy")).toEqual([]);
  });

  it("returns everything for an empty query", () => {
    expect(ids("   ")).toHaveLength(catalog.length);
  });

  it("orders by relevance in the marketplace filter, by price otherwise", () => {
    const relevance = filterCatalog(catalog, { ...emptyFilters, search: "teams", sort: "relevance" }).map((i) => i.id);
    expect(relevance[0]).toBe("teams");
    const byPrice = filterCatalog(catalog, { ...emptyFilters, search: "teams", sort: "price-asc" }).map((i) => i.id);
    expect(byPrice).toEqual(["teams", "tent", "e3", "e5"]);
  });
});
