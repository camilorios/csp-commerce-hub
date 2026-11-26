import { screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it } from "vitest";
import { expectNoAxeViolations } from "../../test/axe";
import { render } from "../../test/intl";
import type { ReconciliationLineResult, ReconciliationSummary } from "../../lib/types";
import { ReconciliationLinesTable, signedUsd } from "./ReconciliationLinesTable";

const line = (over: Partial<ReconciliationLineResult>) => ({
  id: 1, organizationId: "o", customerName: "Contoso", productName: "Microsoft 365 Business Basic", subscriptionId: "SUB-1", chargeType: "new",
  chargeStartDate: null, chargeEndDate: null, microsoftQuantity: 10, customerQuantity: 10, microsoftCostUsd: 60, billedUsd: 72, differenceUsd: 0,
  status: "Match", pricingBasis: "catalog", ...over }) as ReconciliationLineResult;

const summary = (over: Partial<ReconciliationSummary> = {}) => ({
  lines: 5, subtotal: 212, tax: 0, total: 212, statementsCost: 0, variance: 0, byChargeType: [], unassignedCustomers: [],
  unresolvedLines: 3, unresolvedDifferenceUsd: 36, lineResultsTruncated: false,
  statusCounts: { match: 1, quantityDiff: 1, noSubscription: 1, noPrice: 1, adjustment: 1 },
  lineResults: [
    line({ id: 2, status: "NoSubscription", customerName: "Tailspin", customerQuantity: null, billedUsd: null, microsoftQuantity: 4, microsoftCostUsd: 24, differenceUsd: 24 }),
    line({ id: 3, status: "QuantityDiff", subscriptionId: "SUB-DIFF", microsoftQuantity: 12, microsoftCostUsd: 72, billedUsd: null, differenceUsd: 12 }),
    line({ id: 5, status: "NoPrice", productName: "Producto sin catálogo", microsoftQuantity: 5, customerQuantity: 5, microsoftCostUsd: 50 }),
    line({ id: 1 }),
    line({ id: 4, status: "Adjustment", chargeType: "addQuantity", microsoftQuantity: 2, microsoftCostUsd: 6, differenceUsd: -3 }),
  ],
  ...over }) as ReconciliationSummary;

const bodyRows = () => within(screen.getByRole("table")).getAllByRole("row").slice(1);

// DIFF-LINE-01
describe("ReconciliationLinesTable", () => {
  it("shows Microsoft's quantity against the customer's, the result and the signed difference per line", async () => {
    const { container } = render(<ReconciliationLinesTable summary={summary()} invoiceNumber="G016907411" />);
    expect(screen.getByRole("heading", { name: "Diferencia por línea" })).toBeInTheDocument();
    expect(screen.getByTestId("lines-unresolved")).toHaveTextContent("3 líneas sin resolver · diferencia +");
    const rows = bodyRows();
    expect(rows).toHaveLength(5);
    const diff = rows[1];
    expect(within(diff).getByText("Diferencia de cantidad")).toBeInTheDocument();
    expect(within(diff).getByText("SUB-DIFF · new")).toBeInTheDocument();
    expect(diff).toHaveTextContent("12 / 10 (+2)");
    expect(rows[0]).toHaveTextContent("4 / —");
    expect(within(diff).getByTestId("line-difference").textContent).toMatch(/^\+.*12/);
    // Not on a statement yet: a dash with the reason, never an invented amount.
    expect(within(diff).getByText(/Aún sin estado de cuenta/)).toBeInTheDocument();
    expect(within(rows[0]).getByText("Sin suscripción en portal")).toBeInTheDocument();
    expect(within(rows[4]).getByTestId("line-difference").textContent).toMatch(/^−/);
    expect(screen.getByText(/positivo = el partner pierde margen/)).toBeInTheDocument();
    await expectNoAxeViolations(container);
  });

  it("filters with chips whose counters add up to the total", async () => {
    render(<ReconciliationLinesTable summary={summary()} invoiceNumber="G016907411" />);
    const chips = screen.getByRole("group", { name: "Filtrar líneas por resultado" });
    const counts = ["match", "quantityDiff", "noSubscription", "noPrice", "adjustment"].map((k) => Number(within(chips).getByTestId(`lines-chip-${k}`).querySelector("span")!.textContent));
    expect(counts.reduce((a, b) => a + b, 0)).toBe(Number(within(chips).getByTestId("lines-chip-all").querySelector("span")!.textContent));
    expect(within(chips).getByTestId("lines-chip-all")).toHaveAttribute("aria-pressed", "true");

    await userEvent.click(within(chips).getByTestId("lines-chip-noPrice"));
    expect(within(chips).getByTestId("lines-chip-noPrice")).toHaveAttribute("aria-pressed", "true");
    expect(bodyRows()).toHaveLength(1);
    expect(within(bodyRows()[0]).getByText("Producto sin catálogo")).toBeInTheDocument();
  });

  it("says when only the first lines are listed and when everything is reconciled", () => {
    const { unmount } = render(<ReconciliationLinesTable summary={summary({ lines: 1500, lineResultsTruncated: true })} invoiceNumber="G1" />);
    expect(screen.getByText(/Se muestran 5 de 1500 líneas/)).toBeInTheDocument();
    unmount();
    render(<ReconciliationLinesTable summary={summary({ unresolvedLines: 0, unresolvedDifferenceUsd: 0 })} invoiceNumber="G1" />);
    expect(screen.getByTestId("lines-unresolved")).toHaveTextContent("Todas las líneas están conciliadas.");
  });

  it("signs amounts as text", () => {
    const usd = (v: number) => `$${v.toFixed(2)}`;
    expect([signedUsd(12, usd), signedUsd(-3, usd), signedUsd(0, usd)]).toEqual(["+$12.00", "−$3.00", "$0.00"]);
  });
});
