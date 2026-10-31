import { describe, expect, it } from "vitest";
import type { CatalogItem } from "./types";
import { matchLicense, quoteDetails, tierFor, useCases } from "./useCases";

const item = (id: string, name: string, termDuration = "P1Y", billingCycle = "monthly", kind: CatalogItem["kind"] = "Microsoft365License"): CatalogItem => ({
  id, sku: id, name, description: null, categoryId: "c", kind, termDuration, billingCycle, minQuantity: 1, maxQuantity: 300,
  price: { unitPriceUsd: 22, localCurrency: null, unitPriceLocal: null, exchangeRate: null, exchangeRateDate: null },
  badge: null, bestFor: null, highlights: [], isFeatured: false, isQuoteOnly: false, productKey: id,
});

describe("use cases", () => {
  const devices = useCases.find((u) => u.id === "device-management")!;

  it("switches from Business Premium to E3/E5 above 300 users", () => {
    expect(tierFor(devices, 300).base.map((l) => l.name)).toEqual(["Microsoft 365 Business Premium"]);
    expect(tierFor(devices, 301).base.map((l) => l.name)).toEqual(["Microsoft 365 E3", "Microsoft 365 E5"]);
    expect(tierFor(useCases.find((u) => u.id === "zero-touch")!, 50).addOns.map((l) => l.name)).toEqual(["Microsoft Intune Suite"]);
  });

  it("matches catalog items preferring annual-monthly and avoiding no-Teams variants", () => {
    const items = [
      item("m", "Microsoft 365 E3 (mensual)", "P1M"),
      item("noteams", "Microsoft 365 E3 (no Teams)"),
      item("y", "Microsoft 365 E3"),
      item("svc", "Microsoft 365 E3 rollout", "P1M", "monthly", "ManagedService"),
    ];
    expect(matchLicense(items, "Microsoft 365 E3")?.id).toBe("y");
    expect(matchLicense(items, "Microsoft 365 E3 (no Teams)")?.id).toBe("noteams");
    expect(matchLicense(items, "Microsoft Intune Suite")).toBeUndefined();
  });

  it("summarizes the recommendation for the quote", () => {
    const text = quoteDetails(devices, tierFor(devices, 120), 120, "Tenemos 3 sedes");
    expect(text).toContain("Usuarios: 120 (Hasta 300 usuarios)");
    expect(text).toContain("Microsoft 365 Business Premium");
    expect(text.endsWith("Tenemos 3 sedes")).toBe(true);
  });
});
