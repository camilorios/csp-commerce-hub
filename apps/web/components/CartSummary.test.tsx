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
});
