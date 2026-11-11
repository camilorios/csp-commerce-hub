import { fireEvent, screen, within } from "@testing-library/react";
import { render } from "../../../../test/intl";
import { describe, expect, it, vi } from "vitest";
import { operator } from "../../../../test/fixtures";
import type { SubscriptionChange } from "../../../../lib/types";

const api = { subscriptionChanges: vi.fn(), subscriptionChangesCsv: vi.fn(), organizations: vi.fn() };
vi.mock("../../../../lib/session", () => ({ useSession: () => ({ api, me: operator, organizationId: null }) }));

const { default: ChangeLogPage } = await import("./page");
const { groupByOrder } = await import("../../../../lib/changeLog");

const base: SubscriptionChange = {
  id: "r1", occurredAt: "2026-11-11T16:37:10Z", organizationId: "org-1", organizationName: "CCoE", customerTenantId: "cdffd03c-0000-0000-0000-000000000000",
  actorObjectId: "726de0c4-0000-0000-0000-000000000000", actorName: "Alber Perez", actorUpn: "alber.perez@tigocloudcsp.onmicrosoft.com", actorRole: "Admin",
  source: "SelfServicePortal", action: "Increase", subscriptionId: "d85b6696-0000-0000-0000-000000000000", partnerCenterSubscriptionId: "91cb7aae",
  productName: "Enterprise Mobility + Security E5", quantityBefore: 1, quantityAfter: 2, statusBefore: "active", statusAfter: "active",
  result: "Requested", resultCode: null, detail: "Solicitado: 1 → 2 licencias", partnerCenterRequestId: null,
  orderId: "c0bd0e65-0000-0000-0000-000000000000", orderNumber: "ORD-20261111-F1DEBFC8", correlationId: "bf355172", ipAddress: "100.100.0.33", userAgent: "Mozilla/5.0",
};
const requested = base;
const sent: SubscriptionChange = {
  ...base, id: "r2", occurredAt: "2026-11-11T16:37:12Z", result: "Sent", resultCode: "partner-center-accepted",
  detail: "Enviado a Microsoft: 1 → 2 licencias (Microsoft respondió 202; pendiente de confirmación)",
  partnerCenterRequestId: "50ad0bc6-53c7-41c2-a754-aa60a6f71aed", correlationId: base.orderId, ipAddress: null, userAgent: null,
};
const applied: SubscriptionChange = {
  ...sent, id: "r3", occurredAt: "2026-11-11T16:39:02Z", actorObjectId: null, actorName: null, actorUpn: null, actorRole: "System",
  source: "PendingReconciler", result: "Applied", resultCode: "partner-center-confirmed", detail: "Aplicado en Microsoft: 1 → 2 licencias",
};
const detected: SubscriptionChange = {
  ...base, id: "r4", occurredAt: "2026-11-11T13:26:00Z", actorObjectId: null, actorName: null, actorUpn: null, actorRole: "System",
  source: "PartnerCenterSync", action: "StatusChange", productName: "Microsoft 365 E5 without Audio Conferencing", quantityBefore: 1, quantityAfter: 1,
  statusAfter: "deleted", result: "Detected", resultCode: "detected-deleted-in-partner-center", detail: "Detectado en Microsoft: eliminada",
  orderId: null, orderNumber: null, ipAddress: null, userAgent: null,
};
const page = (items: SubscriptionChange[]) => ({ items, page: 1, pageSize: 50, totalCount: items.length });

describe("change log (CHANGELOG-APPLIED-01)", () => {
  it("labels every step clearly and shows the confirmation of Microsoft", async () => {
    api.organizations.mockResolvedValue({ items: [], page: 1, pageSize: 50, totalCount: 0 });
    api.subscriptionChanges.mockResolvedValue(page([applied, sent, requested, detected]));
    render(<ChangeLogPage />);

    const table = await screen.findByRole("table");
    for (const label of ["Solicitado", "Enviado a Microsoft", "Aplicado", "Detectado en Microsoft"]) {
      expect(within(table).getByText(label, { selector: ".badge" })).toBeInTheDocument();
    }
    expect(within(table).getByText("Aplicado en Microsoft: 1 → 2 licencias")).toBeInTheDocument();
    expect(within(table).getByText("Reconciliador de pendientes")).toBeInTheDocument();
    // The filter offers the steps by their names.
    const result = screen.getByRole("combobox", { name: "Resultado" });
    expect(within(result).getAllByRole("option").map((o) => o.textContent)).toEqual(expect.arrayContaining(
      ["Solicitado", "Enviado a Microsoft", "Aplicado", "No confirmado", "Rechazado", "Error"]));
  });

  it("groups the steps of one order, oldest first, and opens an order's steps from its number", async () => {
    api.organizations.mockResolvedValue({ items: [], page: 1, pageSize: 50, totalCount: 0 });
    api.subscriptionChanges.mockResolvedValue(page([applied, sent, requested, detected]));
    render(<ChangeLogPage />);
    await screen.findByRole("table");

    fireEvent.click(screen.getAllByRole("button", { name: "ORD-20261111-F1DEBFC8" })[0]);
    expect(api.subscriptionChanges).toHaveBeenLastCalledWith(expect.objectContaining({ order: "ORD-20261111-F1DEBFC8" }), 1, 50);
    expect(screen.getByRole("checkbox", { name: "Agrupar por pedido" })).toBeChecked();
    const group = await screen.findByRole("rowgroup", { name: "Pedido ORD-20261111-F1DEBFC8" });
    expect(group).toHaveTextContent("Solicitado → Enviado a Microsoft → Aplicado");
  });

  it("exports the CSV with the labels of the portal's language", async () => {
    api.organizations.mockResolvedValue({ items: [], page: 1, pageSize: 50, totalCount: 0 });
    api.subscriptionChanges.mockResolvedValue(page([requested]));
    api.subscriptionChangesCsv.mockResolvedValue(new Blob(["x"]));
    URL.createObjectURL = vi.fn(() => "blob:x");
    URL.revokeObjectURL = vi.fn();
    render(<ChangeLogPage />);
    await screen.findByRole("table");
    fireEvent.click(screen.getByRole("button", { name: "Exportar CSV" }));
    await vi.waitFor(() => expect(api.subscriptionChangesCsv).toHaveBeenCalledWith({}, "es"));
  });

  it("keeps rows without an order on their own", () => {
    const groups = groupByOrder([applied, detected, sent, requested]);
    expect(groups.map((g) => g.orderNumber)).toEqual(["ORD-20261111-F1DEBFC8", null]);
    expect(groups[0].rows.map((r) => r.result)).toEqual(["Requested", "Sent", "Applied"]);
  });
});
