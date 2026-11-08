import { labels } from "../test/intl";
import { describe, expect, it } from "vitest";
import { buildItemFromOffer, isGuid, kindFor, slugify, suggestSku, withPublication, listPrice, effectiveMargin, importableOffers, matchOffer, offerIdentity } from "./catalogAdmin";
import type { CatalogItemAdmin, ProductOffer } from "./types";

const offer: ProductOffer = {
  skuId: "0001", skuTitle: "Microsoft 365 Business Basic", minimumQuantity: 1, maximumQuantity: 300, isTrial: false,
  availabilityId: "CFQ7TTC0K971", catalogItemId: "CFQ7TTC0LH18:0001:CFQ7TTC0K971", termDuration: "P1Y", billingCycle: "monthly",
  termDescription: "One-Year commitment",
};

describe("catalog admin helpers", () => {
  it("slugifies Spanish names", () => {
    expect(slugify("Licencias Microsoft 365 — Educación")).toBe("licencias-microsoft-365-educacion");
    expect(slugify("  ")).toBe("");
  });

  it("labels offers and suggests unique internal SKUs", () => {
    expect(labels("es").offer(offer)).toBe("Microsoft 365 Business Basic · anual · pago mensual");
    expect(labels("en").offer({ ...offer, isTrial: true })).toBe("Microsoft 365 Business Basic · annual · billed monthly · trial");
    expect(suggestSku("CFQ7TTC0LH18", offer)).toBe("CFQ7TTC0LH18-0001-P1Y-MONTHLY");
  });

  it("builds the API payload with the full Partner Center mapping", () => {
    const payload = buildItemFromOffer("CFQ7TTC0LH18", "OnlineServicesNCE", offer, {
      categoryId: "cat-1", name: " Business Basic anual ", sku: "BB-ANUAL", costUsd: "6", marginPercent: "15", publish: true,
    });
    expect(payload).toMatchObject({
      sku: "BB-ANUAL", name: "Business Basic anual", kind: "Microsoft365License", termDuration: "P1Y", billingCycle: "monthly",
      costUsd: 6, defaultMarginPercent: 15, minQuantity: 1, maxQuantity: 300, isPublished: true,
      partnerCenterProductId: "CFQ7TTC0LH18", partnerCenterSkuId: "0001", partnerCenterAvailabilityId: "CFQ7TTC0K971",
    });
    expect(kindFor("Azure")).toBe("AzurePlan");
  });

  it("toggles publication keeping the concurrency stamp", () => {
    const item = { id: "i", sku: "S", name: "N", description: null, categoryId: "c", kind: "Microsoft365License", termDuration: "P1M",
      billingCycle: "monthly", minQuantity: 1, maxQuantity: 10, costUsd: 5, defaultMarginPercent: 10, isPublished: false,
      partnerCenterProductId: "P", partnerCenterSkuId: "0001", partnerCenterAvailabilityId: "A", concurrencyStamp: "stamp-9",
      listPrice: { unitPriceUsd: 5.5, localCurrency: null, unitPriceLocal: null, exchangeRate: null, exchangeRateDate: null },
      fixedListPriceUsd: null, publishToAllCustomers: true, audience: [], badge: null, bestFor: null, highlights: ["Teams"], isFeatured: false, isQuoteOnly: false } satisfies CatalogItemAdmin;
    expect(withPublication(item, true)).toMatchObject({ isPublished: true, concurrencyStamp: "stamp-9", sku: "S", highlights: ["Teams"] });
    expect(listPrice(6, 20, null)).toBe(7.2);
    expect(listPrice(6, 20, 6.75)).toBe(6.75);
    expect(effectiveMargin(6, 7.5)).toBe(25);
    expect(effectiveMargin(0, 7.5)).toBeNull();
  });

  it("orders importable offers and skips imported ones", () => {
    const o = (availabilityId: string, termDuration: string, billingCycle: string, extra: Partial<ProductOffer> = {}): ProductOffer => ({
      skuId: "0001", skuTitle: "X", minimumQuantity: 1, maximumQuantity: 300, isTrial: false, availabilityId, catalogItemId: null,
      termDuration, billingCycle, termDescription: null, ...extra });
    // Partner Center sets its own catalogItemId on every offer; only our catalog decides what is already imported.
    const result = importableOffers("P", [o("m", "P1M", "monthly", { catalogItemId: "pc" }), o("t", "P1M", "none", { isTrial: true }), o("y", "P1Y", "monthly"), o("done", "P1Y", "annual")],
      new Set([offerIdentity("P", "0001", "P1Y", "annual")]));
    expect(result.map((x) => x.availabilityId)).toEqual(["y", "m", "t"]);
    expect(matchOffer([o("trial", "P1M", "monthly", { isTrial: true }), o("paid", "P1M", "monthly")], "0001", "P1M", "monthly")?.availabilityId).toBe("paid");
    expect(matchOffer([o("x", "P1Y", "annual")], "0001", "P1M", "monthly")).toBeUndefined();
  });

  it("validates Entra object IDs", () => {
    expect(isGuid("21fbaa88-c263-4a14-b8d5-6ce2dea55f4c")).toBe(true);
    expect(isGuid("not-a-guid")).toBe(false);
  });
});
