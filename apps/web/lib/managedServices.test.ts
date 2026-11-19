import { describe, expect, it } from "vitest";
import { managedServiceItem, managedServicesTemplate, withPublication } from "./catalogAdmin";
import { canConfirmPlan, canEndPlan, enrollmentState, groupByServiceLine, isPercentLine, isPercentPlan, percentText } from "./managedServices";
import type { CatalogItem, CatalogItemAdmin } from "./types";

const plan = (id: string, name: string, line: "Microsoft365" | "Azure", percent: number): CatalogItem => ({
  id, sku: id, name, description: null, categoryId: "svc", kind: "ManagedService", termDuration: null, billingCycle: "monthly",
  minQuantity: 1, maxQuantity: 1, badge: null, bestFor: null, highlights: [], isFeatured: false, isQuoteOnly: false, productKey: id,
  price: null, pricingModel: "PercentOfStatement", serviceLine: line, percentOfStatement: percent, percentBase: line,
});

describe("managed-services plans (MANAGED-01)", () => {
  it("groups percentage plans by service line, Microsoft 365 first, from the lowest percentage", () => {
    const groups = groupByServiceLine([
      plan("az-vip", "VIP", "Azure", 25), plan("m-ent", "Enterprise", "Microsoft365", 15), plan("az-bus", "Business", "Azure", 10),
      plan("m-bus", "Business", "Microsoft365", 10), { ...plan("lic", "E3", "Microsoft365", 0), pricingModel: "PerUnit", percentOfStatement: null },
    ]);
    expect(groups.map((g) => [g.line, g.plans.map((p) => p.name)])).toEqual([
      ["Microsoft365", ["Business", "Enterprise"]],
      ["Azure", ["Business", "VIP"]],
    ]);
  });

  it("recognizes percentage plans and lines, and prints percentages without trailing zeros", () => {
    expect(isPercentPlan(plan("x", "VIP", "Azure", 25))).toBe(true);
    expect(isPercentPlan({ pricingModel: "PerUnit", percentOfStatement: null })).toBe(false);
    expect(isPercentLine({ percentOfStatement: 15 })).toBe(true);
    expect(isPercentLine({ percentOfStatement: null })).toBe(false);
    expect([percentText(10), percentText(12.5), percentText(15.0)]).toEqual(["10", "12.5", "15"]);
  });

  it("template creates Business 10%, Enterprise 15% and VIP 25% for both lines as percentage drafts", () => {
    const plans = managedServicesTemplate.plans;
    expect(plans.map((p) => `${p.serviceLine}:${p.name}:${p.percent}`)).toEqual([
      "Microsoft365:Business:10", "Microsoft365:Enterprise:15", "Microsoft365:VIP:25",
      "Azure:Business:10", "Azure:Enterprise:15", "Azure:VIP:25",
    ]);
    expect(plans.map((p) => p.name)).not.toContain("Essential");
    expect(plans.map((p) => p.name)).not.toContain("Professional");
    const payload = managedServiceItem(plans[4], "cat-1");
    expect(payload).toMatchObject({
      sku: "MS-AZURE-ENTERPRISE", kind: "ManagedService", pricingModel: "PercentOfStatement", serviceLine: "Azure", percentOfStatement: 15,
      fixedListPriceUsd: null, isQuoteOnly: false, isPublished: false, minQuantity: 1, maxQuantity: 1, termDuration: null, billingCycle: "monthly",
    });
  });

  it("publishing a plan keeps its percentage pricing", () => {
    const item = { ...plan("m-vip", "VIP", "Microsoft365", 25), costUsd: 0, defaultMarginPercent: 0, isPublished: false, partnerCenterProductId: null,
      partnerCenterSkuId: null, partnerCenterAvailabilityId: null, concurrencyStamp: "s", listPrice: { unitPriceUsd: 0 }, fixedListPriceUsd: null,
      publishToAllCustomers: true, audience: [], percentBase: null } as unknown as CatalogItemAdmin;
    expect(withPublication(item, true)).toMatchObject({ isPublished: true, pricingModel: "PercentOfStatement", serviceLine: "Microsoft365", percentOfStatement: 25 });
  });

  it("MANAGED-02: shows each plan's state and only offers the actions the API allows", () => {
    const now = new Date("2026-10-15T12:00:00Z");
    expect(enrollmentState({ status: "Active", endsAt: null }, now)).toBe("Active");
    expect(enrollmentState({ status: "Active", endsAt: "2026-10-31T23:59:59Z" }, now)).toBe("Ending");
    expect(enrollmentState({ status: "Active", endsAt: "2026-09-30T23:59:59Z" }, now)).toBe("Ended");
    expect(enrollmentState({ status: "PendingConfirmation", endsAt: null }, now)).toBe("PendingConfirmation");
    expect(enrollmentState({ status: "Ended", endsAt: "2026-10-15T00:00:00Z" }, now)).toBe("Ended");
    expect(canEndPlan({ status: "Active", endsAt: null })).toBe(true);
    expect(canEndPlan({ status: "PendingConfirmation", endsAt: null })).toBe(true);
    expect(canEndPlan({ status: "Active", endsAt: "2026-10-31T23:59:59Z" })).toBe(false);
    expect(canEndPlan({ status: "Requested", endsAt: null })).toBe(false);
    expect(canConfirmPlan({ status: "PendingConfirmation", endsAt: null })).toBe(true);
    expect(canConfirmPlan({ status: "Active", endsAt: null })).toBe(false);
  });
});
