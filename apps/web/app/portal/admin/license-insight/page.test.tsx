import { fireEvent, screen, waitFor } from "@testing-library/react";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { render } from "../../../../test/intl";
import { customerAdmin, finance, operator } from "../../../../test/fixtures";
import { overview, page } from "../../../../test/licenseInsight";
import type { Me } from "../../../../lib/types";

const ORG = { id: "org-1", name: "Contoso", countryCode: "GT", partnerCenterTenantId: "c0ffee00-0000-4000-8000-00000000c001", status: "Active", concurrencyStamp: "s", createdAt: "2026-10-31T00:00:00Z", gdap: null, portal: "Active" as const };
const api = {
  organizations: vi.fn(async () => ({ items: [ORG], page: 1, pageSize: 25, totalCount: 1 })),
  licenseInsight: vi.fn(),
  licenseInsightUsers: vi.fn(),
  licenseInsightExport: vi.fn(),
  relaunchLicenseInsight: vi.fn(),
};
let me: Me;

vi.mock("../../../../lib/session", () => ({ useSession: () => ({ api, me }) }));
vi.mock("../../../../components/Providers", () => ({ usePortalConfig: () => ({ entra: { clientId: "portal-app" }, brand: { name: "Tigo Business" } }) }));
vi.mock("next/navigation", () => ({ useSearchParams: () => new URLSearchParams() }));

const { default: LicenseInsightConsolePage } = await import("./page");

async function openContoso() {
  fireEvent.change(screen.getByLabelText("Buscar cliente"), { target: { value: "Contoso" } });
  fireEvent.click(screen.getByRole("button", { name: "Buscar" }));
  fireEvent.click(await screen.findByRole("button", { name: "Contoso" }));
  await screen.findByRole("heading", { name: "Uso de licencias de Contoso" });
}

describe("license insight in the partner console (LICENSE-INSIGHT-01 phase 2)", () => {
  beforeEach(() => {
    api.licenseInsight.mockReset().mockResolvedValue(overview());
    api.licenseInsightUsers.mockReset().mockResolvedValue(page([]));
    api.relaunchLicenseInsight.mockReset().mockResolvedValue(overview().latestRun);
  });

  it("an operator (ManageOrganizations) sees the report, exports and relaunches", async () => {
    me = { ...operator, features: { licenseInsight: true } };
    render(<LicenseInsightConsolePage />);
    await openContoso();

    expect(api.licenseInsight).toHaveBeenCalledWith("org-1", "partner");
    expect(await screen.findByRole("button", { name: "Exportar a Excel" })).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Relanzar" }));
    await waitFor(() => expect(api.relaunchLicenseInsight).toHaveBeenCalledWith("org-1"));
    expect(await screen.findByText(/Lectura en cola/)).toBeInTheDocument();
  });

  it("FinanceAnalyst sees and exports, but never «Relanzar»", async () => {
    me = { ...finance, features: { licenseInsight: true } };
    render(<LicenseInsightConsolePage />);
    await openContoso();

    expect(await screen.findByRole("button", { name: "Exportar a Excel" })).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Relanzar" })).not.toBeInTheDocument();
  });

  it("customers and a console without the feature get no view", () => {
    me = { ...customerAdmin, features: { licenseInsight: true } };
    const { unmount } = render(<LicenseInsightConsolePage />);
    expect(screen.getByRole("alert")).toHaveTextContent("solo para operadores del partner");
    unmount();
    me = { ...operator, features: { licenseInsight: false } };
    render(<LicenseInsightConsolePage />);
    expect(screen.getByRole("alert")).toBeInTheDocument();
    expect(api.organizations).not.toHaveBeenCalled();
  });
});
