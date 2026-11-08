import { screen } from "@testing-library/react";
import { render } from "../test/intl";
import { describe, expect, it } from "vitest";
import { BelowCostApproval, belowCostReady, noBelowCost } from "./BelowCostApproval";

describe("BelowCostApproval", () => {
  it("warns about a loss and only lets a PlatformAdmin approve it", () => {
    const { rerender } = render(<BelowCostApproval priceUsd={8} costUsd={10} isPlatformAdmin={false} value={noBelowCost} onChange={() => {}} />);
    expect(screen.getByText(/venderías con pérdida/)).toBeInTheDocument();
    expect(screen.queryByRole("checkbox")).not.toBeInTheDocument();

    rerender(<BelowCostApproval priceUsd={8} costUsd={10} isPlatformAdmin value={noBelowCost} onChange={() => {}} />);
    expect(screen.getByRole("checkbox", { name: /Autorizo vender/ })).toBeInTheDocument();
  });

  it("renders nothing above cost and requires a justification below it", () => {
    const { container } = render(<BelowCostApproval priceUsd={12} costUsd={10} isPlatformAdmin value={noBelowCost} onChange={() => {}} />);
    expect(container).toBeEmptyDOMElement();
    expect(belowCostReady(12, 10, noBelowCost)).toBe(true);
    expect(belowCostReady(8, 10, { allow: true, justification: "corta" })).toBe(false);
    expect(belowCostReady(8, 10, { allow: true, justification: "Promoción de lanzamiento" })).toBe(true);
  });
});
