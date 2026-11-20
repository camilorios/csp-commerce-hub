import { screen } from "@testing-library/react";
import { describe, expect, it, vi } from "vitest";
import type { Api } from "../lib/api";
import type { ProvisioningOperation } from "../lib/types";
import { operator, order } from "../test/fixtures";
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
