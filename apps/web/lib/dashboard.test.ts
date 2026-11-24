import { translator } from "../test/intl";
import { describe, expect, it } from "vitest";
import { ADMIN, customerAdmin, customerUser, order, USER } from "../test/fixtures";
import { activeLicenses, awaitingMyApproval, latestStatement, reviewItems, monthlyEstimate, recentOrders, recommendations, upcomingRenewals } from "./dashboard";
import type { CatalogItem, Statement, Subscription } from "./types";

function sub(id: string, name: string, overrides: Partial<Subscription> = {}): Subscription {
  return {
    id, partnerCenterSubscriptionId: `pc-${id}`, offerId: null, offerName: name, friendlyName: null, productType: null, quantity: 10,
    status: "active", billingCycle: "monthly", termDuration: "P1Y", autoRenewEnabled: true, isTrial: false, commitmentEndDate: null,
    cancellationAllowedUntilDate: null, lastSyncedAt: "2026-11-01T00:00:00Z", missingFromSourceSince: null, minQuantity: null, maxQuantity: null,
    unitPriceUsd: null, isTermBased: true, awaitingSubscriptionId: false, supportsQuantityChange: true, cancellationWindowHours: 144, ...overrides,
  };
}

const catalogItem = (id: string, name: string, price: number, overrides: Partial<CatalogItem> = {}): CatalogItem => ({
  id, sku: id.toUpperCase(), name, description: null, categoryId: "cat", kind: "Microsoft365License", termDuration: "P1Y", billingCycle: "monthly",
  minQuantity: 1, maxQuantity: 300, badge: null, bestFor: null, highlights: [], isFeatured: false, isQuoteOnly: false, productKey: id,
  price: { unitPriceUsd: price } as CatalogItem["price"], ...overrides,
});

const now = new Date("2026-11-07T12:00:00Z");

describe("customer home panel (UX-10)", () => {
  it("estimates the monthly cost of active subscriptions, spreading annual charges", () => {
    const subs = [
      sub("a", "Microsoft 365 E3", { quantity: 12, unitPriceUsd: 36 }),                          // 432 / month
      sub("b", "Business Basic", { quantity: 10, unitPriceUsd: 72, billingCycle: "annual" }),    // 720 / 12 = 60
      sub("c", "Visio", { unitPriceUsd: null }),                                                  // unpriced
      sub("d", "Old", { status: "suspended", unitPriceUsd: 100 }),                                // inactive
    ];
    expect(monthlyEstimate(subs)).toEqual({ totalUsd: 492, priced: 2, unpriced: 1 });
  });

  it("lists commitments ending in the next 30 days, soonest first", () => {
    const subs = [
      sub("late", "E3", { commitmentEndDate: "2026-12-20T00:00:00Z" }),
      sub("soon", "E5", { commitmentEndDate: "2026-11-10T00:00:00Z" }),
      sub("mid", "BP", { commitmentEndDate: "2026-12-01T00:00:00Z" }),
      sub("past", "BB", { commitmentEndDate: "2026-11-01T00:00:00Z" }),
      sub("none", "Visio"),
    ];
    expect(upcomingRenewals(subs, now).map((r) => [r.subscription.id, r.daysLeft])).toEqual([["soon", 3], ["mid", 24]]);
  });

  it("only counts orders that I can approve (not my own submission, not as a plain user)", () => {
    const fromUser = order({ id: "o1", status: "PendingCustomerApproval", submittedBy: USER });
    const mine = order({ id: "o2", status: "PendingCustomerApproval", submittedBy: ADMIN });
    const atPartner = order({ id: "o3", status: "PendingPartnerReview", submittedBy: USER });
    expect(awaitingMyApproval([fromUser, mine, atPartner], customerAdmin).map((o) => o.id)).toEqual(["o1"]);
    expect(awaitingMyApproval([fromUser], customerUser)).toEqual([]);
  });

  it("shows the latest submitted orders without carts and the latest statement", () => {
    const orders = [
      order({ id: "draft", status: "Draft", createdAt: "2026-11-06T00:00:00Z" }),
      order({ id: "old", status: "Provisioned", submittedAt: "2026-10-01T00:00:00Z" }),
      order({ id: "new", status: "PendingPartnerReview", submittedAt: "2026-11-05T00:00:00Z" }),
    ];
    expect(recentOrders(orders).map((o) => o.id)).toEqual(["new", "old"]);
    const statements = [{ id: "s9", number: "9", periodStart: "2026-09-01" }, { id: "s10", number: "10", periodStart: "2026-10-01" }] as Statement[];
    expect(latestStatement(statements)?.id).toBe("s10");
    expect(latestStatement([])).toBeNull();
  });

  it("recommends Copilot to E3 customers and skips what they already have or the catalog lacks", () => {
    const catalog = [
      catalogItem("copilot", "Microsoft 365 Copilot", 30),
      catalogItem("e5sec", "Microsoft 365 E5 Security", 12),
      catalogItem("bp", "Microsoft 365 Business Premium", 22),
    ];
    const e3 = [sub("a", "Microsoft 365 E3", { quantity: 12 })];
    const recs = recommendations(e3, catalog);
    expect(recs.map((r) => r.id)).toEqual(["copilot", "e5-security"]);
    expect(recs[0]).toMatchObject({ licenses: 12, plan: "Microsoft 365 E3" });
    expect(translator("es")(`dashboard.reason.${recs[0].id}`, { n: recs[0].licenses, plan: recs[0].plan }))
      .toBe("Tienes 12 licencias de Microsoft 365 E3: Copilot añade IA en Word, Excel, Outlook y Teams.");
    expect(translator("en")(`dashboard.reason.${recs[0].id}`, { n: 1, plan: recs[0].plan }))
      .toBe("You have 1 license of Microsoft 365 E3: Copilot adds AI to Word, Excel, Outlook and Teams.");
    expect(recs[0].item.sku).toBe("COPILOT");

    expect(recommendations([...e3, sub("b", "Microsoft 365 Copilot")], catalog).map((r) => r.id)).toEqual(["e5-security"]);
    expect(recommendations(e3, [])).toEqual([]);
    expect(recommendations([sub("c", "Microsoft 365 Business Basic", { quantity: 1 })], catalog).map((r) => r.id)).toEqual(["business-premium"]);
  });

  it("lists what waits on the customer: failed provisioning, my approvals, renewals and a new statement (CSPHUB-UI-12)", () => {
    const at = new Date("2026-11-20T12:00:00Z");
    const orders = [
      order({ id: "f", number: "ORD-F", status: "ProvisioningFailed", submittedAt: "2026-11-18T12:00:00Z" }),
      order({ id: "a", number: "ORD-A", status: "PendingCustomerApproval", submittedBy: USER, submittedAt: "2026-11-19T12:00:00Z" }),
      order({ id: "p", number: "ORD-P", status: "Provisioned" }),
    ];
    const renewal = { subscription: sub("r", "E3", { commitmentEndDate: "2026-12-01T00:00:00Z" }), daysLeft: 11 };
    const fresh = [{ id: "st", number: "1", periodStart: "2026-10-01", issuedAt: "2026-11-05T00:00:00Z" }] as Statement[];
    const items = reviewItems({ orders, renewals: [renewal], statements: fresh, me: customerAdmin, now: at });
    expect(items.map((i) => i.kind)).toEqual(["failed", "approval", "renewal", "statement"]);
    const old = [{ id: "st", number: "1", periodStart: "2026-09-01", issuedAt: "2026-09-05T00:00:00Z" }] as Statement[];
    expect(reviewItems({ orders: null, renewals: null, statements: old, me: customerAdmin, now: at })).toEqual([]);
  });

  it("counts licenses on active subscriptions only", () => {
    expect(activeLicenses([sub("a", "E3", { quantity: 12 }), sub("b", "BB", { quantity: 5, status: "suspended" })])).toBe(12);
  });
});
