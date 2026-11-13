import { screen } from "@testing-library/react";
import { render } from "../test/intl";
import { describe, expect, it } from "vitest";
import { order } from "../test/fixtures";
import { CartSummary } from "./CartSummary";

describe("CartSummary", () => {
  it("shows one charge per billing cycle and never a single mixed total", () => {
    render(<CartSummary order={order({
      totalsByCycle: [{ billingCycle: "monthly", totalUsd: 20 }, { billingCycle: "annual", totalUsd: 120 }],
      estimatedMonthlyUsd: 30,
    })} />);

    expect(screen.getByText("Cargo mensual")).toBeInTheDocument();
    expect(screen.getByText("Cargo anual (al aprovisionar)")).toBeInTheDocument();
    expect(screen.getByText(/Estimado mensual equivalente/)).toBeInTheDocument();
    expect(screen.queryByText(/Total por periodo/)).not.toBeInTheDocument();
  });

  it("does not show an estimate when every line has the same cycle", () => {
    render(<CartSummary order={order({ totalsByCycle: [{ billingCycle: "monthly", totalUsd: 14.4 }], estimatedMonthlyUsd: 14.4 })} />);

    expect(screen.getByText("Cargo mensual")).toBeInTheDocument();
    expect(screen.queryByText(/Estimado mensual equivalente/)).not.toBeInTheDocument();
  });

  it("lists managed-services plans by their percentage of the statement, not as an amount (MANAGED-01)", () => {
    render(<CartSummary order={order({
      totalsByCycle: [],
      lines: [{ id: "m1", kind: "NewSubscription", catalogItemId: "p", targetSubscriptionId: null, quantity: 1, previousQuantity: null, unitPriceUsd: 0,
        lineTotalUsd: 0, itemName: "Enterprise", sku: "MS-M365-ENTERPRISE", termDuration: null, billingCycle: "monthly",
        percentOfStatement: 15, percentBase: "Microsoft365", serviceLine: "Microsoft365" }],
    })} />);

    expect(screen.getByText("Servicios administrados Microsoft 365")).toBeInTheDocument();
    expect(screen.getByText("15% del estado de cuenta")).toBeInTheDocument();
    expect(screen.getByText(/se cobran cada mes en tu estado de cuenta/)).toBeInTheDocument();
    expect(screen.queryByText("Sin cargos todavía.")).not.toBeInTheDocument();
  });
});
