import { describe, expect, it } from "vitest";
import type { CatalogItem } from "./types";
import { labels } from "../test/intl";
import { comparisonRows, filterGroupsByOption, groupVariants, monthlyEquivalent, savingsPercent, toggleCompare } from "./variants";

const item = (sku: string, key: string, term: string, cycle: string, price: number, highlights: string[] = []): CatalogItem => ({
  id: sku, sku, name: "Microsoft 365 E3", description: null, categoryId: "c", kind: "Microsoft365License", termDuration: term,
  billingCycle: cycle, minQuantity: 1, maxQuantity: 300, badge: null, bestFor: null, highlights, isFeatured: false, isQuoteOnly: false,
  productKey: key, price: { unitPriceUsd: price, localCurrency: null, unitPriceLocal: null, exchangeRate: null, exchangeRateDate: null },
});

describe("product variants", () => {
  const monthly = item("E3-M", "e3", "P1M", "monthly", 43.2);
  const annualMonthly = item("E3-YM", "e3", "P1Y", "monthly", 36);
  const annualUpfront = item("E3-YA", "e3", "P1Y", "annual", 432);
  const groups = groupVariants([monthly, annualUpfront, annualMonthly, item("BP", "bp", "P1Y", "monthly", 22)]);

  it("groups variants of one product and shows annual-billed-monthly first", () => {
    expect(groups.map((g) => g.key)).toEqual(["e3", "bp"]);
    expect(groups[0].variants.map((v) => v.sku)).toEqual(["E3-YM", "E3-M", "E3-YA"]);
    expect(groups[0].primary.sku).toBe("E3-YM");
  });

  it("labels variants and computes the saving against month-to-month", () => {
    expect(labels("es").variant(monthly)).toBe("Mensual");
    expect(labels("es").variant(annualUpfront)).toBe("Anual · pago anual");
    expect(labels("en").variant(annualMonthly)).not.toBe(labels("es").variant(annualMonthly));
    expect(monthlyEquivalent(annualUpfront)).toBe(36);
    expect(savingsPercent(annualMonthly, groups[0])).toBe(17);
    expect(savingsPercent(monthly, groups[0])).toBeNull();
  });

  it("builds comparison rows and caps the comparison at three products", () => {
    const rows = comparisonRows([item("A", "a", "P1Y", "monthly", 1, ["Teams", "Intune"]), item("B", "b", "P1Y", "monthly", 1, ["Teams"])]);
    expect(rows).toEqual([{ feature: "Teams", included: [true, true] }, { feature: "Intune", included: [true, false] }]);
    expect(toggleCompare(["a", "b", "c"], "d")).toEqual(["a", "b", "c"]);
    expect(toggleCompare(["a", "b"], "a")).toEqual(["b"]);
  });

  it("keeps products with a variant of the chosen term and billing, showing that variant (CSPHUB-UI-13)", () => {
    const groups = groupVariants([
      item("E3-M", "e3", "P1M", "monthly", 43.2), item("E3-AM", "e3", "P1Y", "monthly", 36), item("E3-AA", "e3", "P1Y", "annual", 432),
      item("BB-AM", "bb", "P1Y", "monthly", 6),
    ]);
    expect(filterGroupsByOption(groups, "", "")).toBe(groups);
    const monthlyTerm = filterGroupsByOption(groups, "P1M", "");
    expect(monthlyTerm.map((g) => g.key)).toEqual(["e3"]);
    expect(monthlyTerm[0].primary.sku).toBe("E3-M");
    const annualBilling = filterGroupsByOption(groups, "P1Y", "annual");
    expect(annualBilling.map((g) => [g.key, g.primary.sku])).toEqual([["e3", "E3-AA"]]);
    expect(filterGroupsByOption(groups, "P3Y", "")).toEqual([]);
  });
});
