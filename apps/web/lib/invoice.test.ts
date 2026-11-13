import { formatter } from "../test/intl";
import { describe, expect, it } from "vitest";
import { invoiceMonth, sectionRows } from "./invoice";
import type { StatementLine } from "./types";

const line = (id: string, category: StatementLine["category"], description: string, quantity: number, revenue: number, subscriptionId: string | null = null): StatementLine => ({
  id, kind: category === "Adjustment" ? "Adjustment" : "Charge", category, description, subscriptionId, quantity, revenue, cost: null, pricingBasis: null,
  chargeStartDate: "2026-09-01T00:00:00Z", chargeEndDate: "2026-09-30T00:00:00Z",
});

describe("monthly invoice", () => {
  it("names the month from the billing period", () => {
    expect(invoiceMonth({ periodStart: "2026-09-01T00:00:00Z", number: "EC-1" }, formatter("es").month)).toBe("Septiembre de 2026");
    expect(invoiceMonth({ periodStart: null, number: "EC-1" }, formatter("es").month)).toBe("EC-1");
    expect(invoiceMonth({ periodStart: "2026-09-01T00:00:00Z", number: "EC-1" }, formatter("en").month)).toBe("September 2026");
  });

  it("merges licenses by product and Azure by subscription", () => {
    const lines = [
      line("1", "License", "Microsoft 365 Business Basic · new", 10, 72),
      line("2", "License", "Microsoft 365 Business Basic · cancelImmediate", -2, -14.4),
      line("3", "AzureConsumption", "Azure plan · usage", 1, 60, "sub-a"),
      line("4", "AzureConsumption", "Azure plan · usage", 1, 40, "sub-b"),
      line("5", "Adjustment", "Descuento por volumen", 1, -5),
    ];
    expect(sectionRows(lines, "License")).toMatchObject([{ description: "Microsoft 365 Business Basic", quantity: 8, amount: 57.6, lines: 2 }]);
    expect(sectionRows(lines, "AzureConsumption").map((r) => r.amount)).toEqual([60, 40]);
    expect(sectionRows(lines, "Adjustment")).toMatchObject([{ description: "Descuento por volumen", amount: -5 }]);
  });

  it("keeps each managed-services plan as its own row with its full description (MANAGED-01)", () => {
    const lines = [
      line("m1", "ManagedService", "Servicios administrados Microsoft 365 · Plan Enterprise · 15% de 1,000.00 USD de Microsoft 365", 1, 150),
      line("m2", "ManagedService", "Servicios administrados Microsoft Azure · Plan VIP · 25% de 200.00 USD de Microsoft Azure", 1, 50),
    ];
    expect(sectionRows(lines, "ManagedService").map((r) => [r.description, r.amount])).toEqual([
      ["Servicios administrados Microsoft 365 · Plan Enterprise · 15% de 1,000.00 USD de Microsoft 365", 150],
      ["Servicios administrados Microsoft Azure · Plan VIP · 25% de 200.00 USD de Microsoft Azure", 50],
    ]);
  });
});

