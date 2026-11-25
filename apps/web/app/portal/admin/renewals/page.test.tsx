import { screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { expectNoAxeViolations } from "../../../../test/axe";
import { describe, expect, it, vi } from "vitest";
import { render } from "../../../../test/intl";
import { operator } from "../../../../test/fixtures";
import type { Renewal } from "../../../../lib/types";
import { renewalFilter } from "../../../../lib/renewals";

const params = vi.hoisted(() => ({ value: new URLSearchParams() }));
vi.mock("next/navigation", () => ({
  useSearchParams: () => params.value,
  usePathname: () => "/portal/admin/renewals",
  useRouter: () => ({ replace: (url: string) => { params.value = new URLSearchParams(url.split("?")[1] ?? ""); } }),
}));

const renewal = (over: Partial<Renewal>): Renewal => ({
  subscriptionId: crypto.randomUUID(), organizationId: "o1", organizationName: "Contoso", offerId: "CFQ7TTC0LCHC:0002:ABC", offerName: "Microsoft 365 Business Premium",
  friendlyName: null, productType: "OnlineServicesNCE", quantity: 10, endDate: "2026-11-30T15:00:00Z", billingCycle: "monthly", termDuration: "P1Y",
  autoRenewEnabled: true, isTrial: false, status: "active", unitPriceUsd: 22, estimatedAmountUsd: 220, ...over,
});

const api = {
  renewals: vi.fn(async () => ({
    days: 30, from: "2026-11-25T15:00:00Z", to: "2026-12-25T15:00:00Z", renewing: 1, ending: 1,
    items: [renewal({}), renewal({ organizationName: "Fabrikam", offerName: "Exchange Online (Plan 1)", autoRenewEnabled: false, unitPriceUsd: null, estimatedAmountUsd: null, quantity: 3 })],
  })),
};
vi.mock("../../../../lib/session", () => ({ useSession: () => ({ api, me: operator, organizationId: null }) }));

const { default: RenewalsPage } = await import("./page");

// RENEWALS-30D-01: cross-customer renewals of the next 30 days.
describe("renewals list", () => {
  it("lists customer, product, quantity, date, billing frequency, auto-renewal and the estimate", async () => {
    const { container } = render(<RenewalsPage />);
    expect(screen.getByRole("heading", { level: 1, name: "Renovaciones" })).toBeInTheDocument();
    const table = await screen.findByRole("table", { name: /renuevan o terminan/ });
    const rows = within(table).getAllByRole("row");
    expect(rows).toHaveLength(3);
    expect(within(table).getByRole("columnheader", { name: /Frecuencia de cobro/ })).toBeInTheDocument();
    expect(within(rows[1]).getByText("Contoso")).toBeInTheDocument();
    expect(within(rows[1]).getByText("Se renueva")).toBeInTheDocument();
    expect(within(rows[1]).getByText(/220\.00/)).toBeInTheDocument();
    expect(within(rows[1]).getByText("/mes")).toBeInTheDocument();
    expect(within(rows[2]).getByText("Termina")).toBeInTheDocument();
    expect(within(rows[2]).getByTitle(/Sin precio/)).toBeInTheDocument();
    expect(api.renewals).toHaveBeenCalledWith(30);
    await expectNoAxeViolations(container);
  });

  it("filters with chips whose counts add up to the total", async () => {
    render(<RenewalsPage />);
    const group = await screen.findByRole("group", { name: "Filtrar renovaciones" });
    expect(await within(group).findByRole("button", { name: "Todas 2" })).toHaveAttribute("aria-pressed", "true");
    await userEvent.click(within(group).getByRole("button", { name: "Terminan 1" }));
    expect(params.value.get("filter")).toBe("ending");
  });

  it("splits renewing and ending by auto-renewal", () => {
    expect(renewalFilter({ autoRenewEnabled: true }, "renewing")).toBe(true);
    expect(renewalFilter({ autoRenewEnabled: true }, "ending")).toBe(false);
    expect(renewalFilter({ autoRenewEnabled: false }, "all")).toBe(true);
  });
});
