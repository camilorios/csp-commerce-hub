import { screen } from "@testing-library/react";
import { render } from "../../test/intl";
import userEvent from "@testing-library/user-event";
import { useState } from "react";
import { describe, expect, it } from "vitest";
import { QuantityInput, quantityError } from "./QuantityInput";

function Harness({ min, max }: { min: number; max: number }) {
  const [value, setValue] = useState<number | null>(min);
  return (
    <>
      <QuantityInput value={value ?? min} min={min} max={max} label="Cantidad" onChange={setValue} />
      <output data-testid="value">{value === null ? "inválido" : value}</output>
    </>
  );
}

describe("QuantityInput", () => {
  it("lets the user type 12 when the minimum is 5", async () => {
    render(<Harness min={5} max={300} />);
    const input = screen.getByRole("textbox", { name: "Cantidad" });

    await userEvent.clear(input);
    await userEvent.type(input, "12");

    expect(input).toHaveValue("12");
    expect(screen.getByTestId("value")).toHaveTextContent("12");
    expect(input).toHaveAttribute("aria-invalid", "false");
  });

  it("shows an inline error for 999 without losing what was typed", async () => {
    render(<Harness min={5} max={300} />);
    const input = screen.getByRole("textbox", { name: "Cantidad" });

    await userEvent.clear(input);
    await userEvent.type(input, "999");
    await userEvent.tab();

    expect(input).toHaveValue("999");
    expect(input).toHaveAttribute("aria-invalid", "true");
    expect(screen.getByRole("alert")).toHaveTextContent("La cantidad máxima es 300.");
    expect(input).toHaveAttribute("aria-describedby", screen.getByRole("alert").id);
    expect(screen.getByTestId("value")).toHaveTextContent("inválido");
  });

  it("shows its errors and controls in English", async () => {
    render(<Harness min={5} max={300} />, { language: "en" });
    const input = screen.getByRole("textbox", { name: "Cantidad" });
    await userEvent.clear(input);
    await userEvent.type(input, "1,5");
    expect(screen.getByRole("alert")).toHaveTextContent("Use whole numbers only.");
    expect(screen.getByRole("button", { name: "Fewer" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "More" })).toBeInTheDocument();
  });

  it("validates text", () => {
    expect(quantityError("", 1, 10)).toEqual({ key: "required" });
    expect(quantityError("1.5", 1, 10)).toEqual({ key: "wholeNumbers" });
    expect(quantityError("0", 1, 10)).toEqual({ key: "min", min: 1 });
    expect(quantityError("11", 1, 10)).toEqual({ key: "max", max: 10 });
    expect(quantityError("10", 1, 10)).toBeNull();
  });
});
