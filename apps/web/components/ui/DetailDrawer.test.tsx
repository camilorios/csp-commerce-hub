import { screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { useState } from "react";
import { describe, expect, it } from "vitest";
import { render } from "../../test/intl";
import { expectNoAxeViolations } from "../../test/axe";
import { DetailDrawer } from "./DetailDrawer";
import { SummaryAside } from "./SummaryAside";

function Harness() {
  const [open, setOpen] = useState(false);
  return (
    <>
      <button onClick={() => setOpen(true)}>Ver detalle</button>
      <DetailDrawer open={open} onClose={() => setOpen(false)} title="Business Premium" subtitle="Anual · mensual">
        <label>Cantidad <input defaultValue="5" /></label>
        <button>Guardar</button>
      </DetailDrawer>
    </>
  );
}

// CSPHUB-UI-04: keyboard behavior of the side panel.
describe("DetailDrawer", () => {
  it("is a labelled modal dialog that traps focus, closes with Esc and returns focus to the opener", async () => {
    render(<Harness />);
    const opener = screen.getByRole("button", { name: "Ver detalle" });
    await userEvent.click(opener);
    const dialog = screen.getByRole("dialog", { name: "Business Premium" });
    expect(dialog).toHaveAttribute("aria-modal", "true");
    const close = screen.getByRole("button", { name: "Cerrar" });
    expect(close).toHaveFocus();

    await userEvent.tab();
    expect(screen.getByRole("textbox", { name: "Cantidad" })).toHaveFocus();
    await userEvent.tab();
    expect(screen.getByRole("button", { name: "Guardar" })).toHaveFocus();
    await userEvent.tab();
    expect(close).toHaveFocus();
    await userEvent.tab({ shift: true });
    expect(screen.getByRole("button", { name: "Guardar" })).toHaveFocus();

    await userEvent.keyboard("{Escape}");
    expect(screen.queryByRole("dialog")).not.toBeInTheDocument();
    expect(opener).toHaveFocus();
  });

  it("closes with the close button and passes axe", async () => {
    render(<Harness />);
    await userEvent.click(screen.getByRole("button", { name: "Ver detalle" }));
    await expectNoAxeViolations(document.body);
    await userEvent.click(screen.getByRole("button", { name: "Cerrar" }));
    expect(screen.queryByRole("dialog")).not.toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Ver detalle" })).toHaveFocus();
  });
});

describe("SummaryAside", () => {
  it("lists the summary as a description list with its total", async () => {
    const { container } = render(
      <SummaryAside title="Resumen" labelId="sum" rows={[{ label: "Precio", value: "USD 22.00 /mes" }, { label: "Plazo", value: "1 año" }]}
        total={{ label: "Total", value: "USD 22.00" }} actions={<button>Agregar al carrito</button>} />,
    );
    expect(screen.getByRole("complementary", { name: "Resumen" })).toBeInTheDocument();
    expect(screen.getByText("Total").nextSibling).toHaveTextContent("USD 22.00");
    await expectNoAxeViolations(container);
  });
});
