import { screen, within } from "@testing-library/react";
import { describe, expect, it, vi } from "vitest";
import { render } from "../../../test/intl";
import { finance, operator, order } from "../../../test/fixtures";
import type { Me } from "../../../lib/types";

const state = vi.hoisted(() => ({ me: null as unknown as Me }));
const api = {
  partnerQueue: vi.fn(async () => [order({ id: "q", number: "ORD-20261123-QUEUE001", status: "PendingPartnerReview" })]),
  ordersInStatus: vi.fn(async () => ({ items: [order({ id: "f", number: "ORD-20261120-FAILED01", status: "ProvisioningFailed" })], nextCursor: null })),
  billingInvoices: vi.fn(async () => [{ id: "inv", invoiceNumber: "G000000011", ingestStatus: "Ingested", billingPeriodStart: "2026-10-01T00:00:00Z", createdAt: "2026-11-01", ingestedAt: "2026-11-02" }]),
  reconciliation: vi.fn(async () => ({ variance: 312, unassignedCustomers: [], lines: 10, total: 100, statementsCost: 88 })),
  renewals: vi.fn(async () => ({ days: 30, from: "2026-11-25T15:00:00Z", to: "2026-12-25T15:00:00Z", renewing: 2, ending: 1, items: [{}, {}, {}] })),
  profitability: vi.fn(async () => [{ organizationId: "o", organizationName: "Northwind Traders", statementId: "s", status: "Approved", cost: 1, revenue: 940, margin: 1, marginPercent: 1, unmappedLines: 0 }]),
};
vi.mock("../../../lib/session", () => ({ useSession: () => ({ api, me: state.me, organizationId: null }) }));

const { default: ConsoleHome } = await import("./page");

// CSPHUB-UI-07: console home with KPIs from existing data and «Requiere tu acción».
describe("console home", () => {
  it("shows KPIs with their period and the actions table for a platform admin", async () => {
    state.me = { ...operator, partnerRoles: ["PlatformAdmin"] };
    render(<ConsoleHome />);
    expect(screen.getByRole("heading", { level: 1, name: "Consola del partner" })).toBeInTheDocument();
    const kpis = screen.getByRole("region", { name: "Indicadores de la consola" });
    expect(await within(kpis).findByRole("link", { name: /Pedidos por aprobar\s?· ahora 1/ })).toHaveAttribute("href", "/portal/admin/approvals");
    expect(await within(kpis).findByRole("link", { name: /Aprovisionamientos fallidos\s?· ahora 1/ })).toHaveAttribute("href", "/portal/admin/approvals#failed");
    // RENEWALS-30D-01: count of the next 30 days, linked to the list.
    expect(await within(kpis).findByRole("link", { name: /Renovaciones\s?· próximos 30 días 3.*2 se renuevan · 1 terminan/ })).toHaveAttribute("href", "/portal/admin/renewals");
    expect(api.renewals).toHaveBeenCalledWith(30);
    expect(await within(kpis).findByRole("link", { name: /Diferencia sin resolver.*312\.00.*Bloquea/ })).toBeInTheDocument();
    const table = screen.getByRole("table", { name: "Requiere tu acción" });
    expect(await within(table).findByRole("link", { name: "ORD-20261120-FAILED01" })).toHaveAttribute("href", "/portal/admin/approvals#failed");
    expect(within(table).getByRole("link", { name: "ORD-20261123-QUEUE001" })).toHaveAttribute("href", "/portal/admin/approvals");
    expect(within(table).getByRole("link", { name: "G000000011" })).toHaveAttribute("href", "/portal/admin/billing");
    expect(within(table).getByRole("link", { name: "Northwind Traders" })).toBeInTheDocument();
  });

  it("shows a finance analyst only the billing KPIs", async () => {
    api.partnerQueue.mockClear();
    state.me = finance;
    render(<ConsoleHome />);
    expect(await screen.findByRole("link", { name: /Última conciliación/ })).toBeInTheDocument();
    expect(await screen.findByRole("link", { name: /Renovaciones/ })).toHaveAttribute("href", "/portal/admin/renewals");
    expect(screen.queryByRole("link", { name: /Pedidos por aprobar/ })).not.toBeInTheDocument();
    expect(api.partnerQueue).not.toHaveBeenCalled();
  });
});
