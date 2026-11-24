import { screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import type { Api } from "../lib/api";
import { customerAdmin, order } from "../test/fixtures";
import { render, translator } from "../test/intl";
import { ProvisioningPanel } from "./ProvisioningPanel";
import { ConfirmDialog } from "./ui/ConfirmDialog";

// CSPHUB-UI-10: NCE purchase copy and disabled buttons that say why.
describe("NCE purchase copy (CSPHUB-UI-10)", () => {
  it.each(["es", "en"] as const)("counts the cancellation window from the purchase in Microsoft, not from submission (%s)", (language) => {
    const t = translator(language);
    const fromPurchase = language === "es" ? /compra en Microsoft/ : /purchase in Microsoft/;
    const notSubmission = language === "es" ? /no (al enviarlo|desde el envío)/ : /not (when you submit it|from submission)/;
    for (const key of ["cart.graceText", "cart.pricesNote", "product.nce.window"] as const) {
      const text = t.markup(key, { strong: (c) => c });
      expect(text, key).toMatch(fromPurchase);
      expect(text, key).toMatch(notSubmission);
    }
    // Submitting for approval only needs the terms; the typed order number belongs to the purchase (provisioning).
    expect(t("cart.termsLead")).toMatch(language === "es" ? /basta aceptar los términos/ : /Accepting the terms is enough/);
  });

  it("explains why the provisioning button is disabled until the order number is typed", async () => {
    const api = { provisioning: vi.fn().mockResolvedValue([]) } as unknown as Api;
    const failed = order({ status: "ProvisioningFailed" });
    render(<ProvisioningPanel api={api} me={customerAdmin} order={failed} onOrderChange={() => {}} />);
    const retry = await screen.findByRole("button", { name: "Reintentar aprovisionamiento" });
    expect(retry).toBeDisabled();
    expect(screen.getByText(`Escribe exactamente ${failed.number} para habilitar la compra en Microsoft.`)).toBeInTheDocument();
    expect(screen.getByText(/empieza cuando Microsoft registra la compra/)).toBeInTheDocument();
    await userEvent.type(screen.getByLabelText(`Escribe ${failed.number} para confirmar`), failed.number);
    expect(retry).toBeEnabled();
    expect(screen.queryByText(/para habilitar la compra en Microsoft/)).not.toBeInTheDocument();
  });

  it("says why a confirmation is disabled until its box is ticked", async () => {
    render(<ConfirmDialog title="¿Estás seguro de tu compra?" open confirmLabel="Enviar pedido" acknowledge="Acepto los términos" onConfirm={() => {}} onClose={() => {}}><p>x</p></ConfirmDialog>);
    expect(screen.getByRole("button", { name: "Enviar pedido" })).toBeDisabled();
    expect(screen.getByText("Marca la casilla de confirmación para habilitar el botón.")).toBeInTheDocument();
    await userEvent.click(screen.getByLabelText("Acepto los términos"));
    expect(screen.queryByText("Marca la casilla de confirmación para habilitar el botón.")).not.toBeInTheDocument();
  });
});
