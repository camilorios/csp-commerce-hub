import { screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import type { Api } from "../lib/api";
import type { ProvisioningOperation } from "../lib/types";
import { customerAdmin, customerUser, operator, order } from "../test/fixtures";
import { render } from "../test/intl";
import { ProvisioningPanel } from "./ProvisioningPanel";

// PROV-AVAIL-01: the incident's operation, as the API now returns it.
const retired: ProvisioningOperation = {
  id: "op-1", orderLineId: "line-1", kind: "NewSubscription", mode: "Live", status: "Failed", attempts: 1,
  partnerCenterOrderId: null, partnerCenterSubscriptionId: null, requestPayload: null,
  error: "Partner Center rejected the availability again after refreshing it once. Partner Center HTTP 400 code 400019 (request r-1).",
  createdAt: "2026-11-20T10:24:10Z", completedAt: "2026-11-20T10:24:20Z",
  failureCode: "availability-retired",
  partnerCenterError: {
    httpStatus: 400, code: "400019", description: null, requestId: "r-1",
    lineErrors: [{ lineItemId: 0, catalogItemId: "CFQ7TTC0HD6T:0001:CFQ7TTC0P3GQ", errorCode: "400019", errorDescription: "Availability CFQ7TTC0P3GQ referenced by line item 0 was not found." }],
  },
};

function api(ops: ProvisioningOperation[]): Api {
  return { provisioning: vi.fn().mockResolvedValue(ops) } as unknown as Api;
}

describe("ProvisioningPanel failure detail (PROV-AVAIL-01)", () => {
  const failed = order({ status: "ProvisioningFailed" });

  it("explains a retired availability in Spanish and keeps Partner Center's line errors", async () => {
    render(<ProvisioningPanel api={api([retired])} me={operator} order={failed} onOrderChange={() => {}} />);

    expect(await screen.findByText(/rechazó la disponibilidad del producto incluso después de actualizarla una vez/)).toBeInTheDocument();
    expect(screen.getByText("Detalle técnico")).toBeInTheDocument();
    expect(screen.getByText(/Availability CFQ7TTC0P3GQ referenced by line item 0 was not found\./)).toBeInTheDocument();
    expect(screen.getByText(/HTTP 400 · 400019/)).toBeInTheDocument();
  });

  it("explains it in English", async () => {
    render(<ProvisioningPanel api={api([{ ...retired, failureCode: "availability-not-found", partnerCenterError: null }])} me={operator} order={failed} onOrderChange={() => {}} />,
      { language: "en" });

    expect(await screen.findByText(/no longer offers this product with the order's term and billing/)).toBeInTheDocument();
    expect(screen.getByText("Technical detail")).toBeInTheDocument();
  });

  it("keeps the raw error for failures without a known reason", async () => {
    render(<ProvisioningPanel api={api([{ ...retired, failureCode: null, partnerCenterError: null, error: "Network error" }])} me={operator} order={failed} onOrderChange={() => {}} />);

    expect(await screen.findByText("Network error")).toBeInTheDocument();
    expect(screen.queryByText("Detalle técnico")).not.toBeInTheDocument();
  });
});

describe("ProvisioningPanel retry for the customer admin (PROV-RETRY-01)", () => {
  const failed = order({ status: "ProvisioningFailed" });
  const platformAdmin = { ...operator, partnerRoles: ["PlatformAdmin" as const] };

  it("offers the customer admin the retry with the typed order number, but no dry run", async () => {
    const provision = vi.fn().mockResolvedValue({});
    const fake = { provisioning: vi.fn().mockResolvedValue([retired]), provision, order: vi.fn().mockResolvedValue(failed) } as unknown as Api;
    render(<ProvisioningPanel api={fake} me={customerAdmin} order={failed} onOrderChange={() => {}} />);

    const retry = await screen.findByRole("button", { name: "Reintentar aprovisionamiento" });
    expect(screen.queryByRole("button", { name: "Simular (sin cambios)" })).not.toBeInTheDocument();
    expect(screen.getByText(/reutiliza el mismo carrito y no compra dos veces/)).toBeInTheDocument();
    expect(retry).toBeDisabled();

    await userEvent.type(screen.getByLabelText(`Escribe ${failed.number} para confirmar`), failed.number);
    await userEvent.click(retry);
    expect(provision).toHaveBeenCalledWith(failed, false, failed.number);
  });

  it("shows a customer user the operation log only", async () => {
    render(<ProvisioningPanel api={api([retired])} me={customerUser} order={failed} onOrderChange={() => {}} />);
    expect(await screen.findByText(/Partner Center rechazó la disponibilidad/)).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Reintentar aprovisionamiento" })).not.toBeInTheDocument();
  });

  it("does not offer the customer admin the first provisioning of an approved order", async () => {
    const view = render(<ProvisioningPanel api={api([])} me={customerAdmin} order={order({ status: "Approved" })} onOrderChange={() => {}} />);
    await Promise.resolve();
    expect(view.container).toBeEmptyDOMElement();
  });

  it("keeps the dry run for the platform admin", async () => {
    render(<ProvisioningPanel api={api([])} me={platformAdmin} order={order({ status: "Approved" })} onOrderChange={() => {}} />);
    expect(await screen.findByRole("button", { name: "Simular (sin cambios)" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Aprovisionar en Microsoft" })).toBeInTheDocument();
  });
});
