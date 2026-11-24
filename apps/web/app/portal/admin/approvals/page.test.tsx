import { screen, within } from "@testing-library/react";
import { render } from "../../../../test/intl";
import { describe, expect, it, vi } from "vitest";
import { operator, order } from "../../../../test/fixtures";
import type { Order } from "../../../../lib/types";

const api = { partnerQueue: vi.fn(), ordersInStatus: vi.fn(async () => ({ items: [] as Order[], nextCursor: null })) };
vi.mock("../../../../lib/session", () => ({ useSession: () => ({ api, me: operator, organizationId: null }) }));

const { default: ApprovalsPage } = await import("./page");

const base = order().lines[0];
const mixed: Order = order({
  id: "o-mixed", number: "ORD-20261111-MIXED001", status: "PendingPartnerReview", submittedAt: "Wed 2026-11-11 7:00 AM (UTC-05:00)",
  lines: [
    { ...base, id: "l1", kind: "NewSubscription", itemName: "Microsoft 365 Business Basic", quantity: 2 },
    { ...base, id: "l2", kind: "Cancellation", itemName: "Microsoft 365 E5 (no Teams) without Audio Conferencing", targetSubscriptionId: "s-m365", quantity: 0, previousQuantity: 1 },
  ],
});
const increase: Order = order({
  id: "o-ems", number: "ORD-20261111-FDB95933", status: "PendingPartnerReview", submittedAt: "Wed 2026-11-11 7:00 AM (UTC-05:00)",
  lines: [{ ...base, id: "l3", kind: "QuantityChange", itemName: "Enterprise Mobility + Security E5", targetSubscriptionId: "s-ems", quantity: 2, previousQuantity: 1 }],
});

describe("partner approvals (QTY-GUARD-01)", () => {
  it("lists what every line does and warns when an order includes a cancellation", async () => {
    api.partnerQueue.mockResolvedValue([mixed, increase]);
    render(<ApprovalsPage />);

    const mixedLines = await screen.findByRole("list", { name: "Líneas del pedido ORD-20261111-MIXED001" });
    expect(within(mixedLines).getByText(/Cancelación/)).toBeInTheDocument();
    expect(screen.getByRole("note")).toHaveTextContent(
      "Este pedido incluye una cancelación (Microsoft 365 E5 (no Teams) without Audio Conferencing): aprobarlo elimina esa suscripción en Microsoft.");

    const emsLines = screen.getByRole("list", { name: "Líneas del pedido ORD-20261111-FDB95933" });
    expect(emsLines).toHaveTextContent("Enterprise Mobility + Security E5 · Cambio de cantidad · de 1 a 2 licencias");
    // Only the order with a cancellation carries the warning.
    expect(screen.getAllByRole("note")).toHaveLength(1);
  });
});

describe("failed provisioning on the approvals page (CSPHUB-UI-07)", () => {
  it("lists the orders whose provisioning failed with their status", async () => {
    api.partnerQueue.mockResolvedValue([]);
    api.ordersInStatus.mockResolvedValueOnce({ items: [order({ id: "o-f", number: "ORD-20261120-FAILED01", status: "ProvisioningFailed" })], nextCursor: null });
    render(<ApprovalsPage />);
    const table = await screen.findByRole("table", { name: "Aprovisionamientos fallidos" });
    const row = (await within(table).findByText("ORD-20261120-FAILED01")).closest("tr")!;
    expect(within(row).getByText("Aprovisionamiento con errores")).toBeInTheDocument();
    expect(api.ordersInStatus).toHaveBeenCalledWith("ProvisioningFailed");
  });
});
