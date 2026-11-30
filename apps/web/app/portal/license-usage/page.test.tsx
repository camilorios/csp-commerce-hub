import { screen } from "@testing-library/react";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { render } from "../../../test/intl";
import { customerAdmin, customerUser } from "../../../test/fixtures";
import { overview, page } from "../../../test/licenseInsight";
import type { Me } from "../../../lib/types";

const api = { licenseInsight: vi.fn(), licenseInsightUsers: vi.fn(), licenseInsightExport: vi.fn() };
const TENANT = "c0ffee00-0000-4000-8000-00000000c001";
let me: Me;

vi.mock("../../../lib/session", () => ({ useSession: () => ({ api, me, organizationId: me.organizations[0]?.id ?? null }) }));
vi.mock("../../../components/Providers", () => ({ usePortalConfig: () => ({ entra: { clientId: "portal-app" }, brand: { name: "Tigo Business" } }) }));

const { default: LicenseUsagePage } = await import("./page");

describe("«Uso de licencias» in the self-service portal (LICENSE-INSIGHT-01 phase 2)", () => {
  beforeEach(() => {
    api.licenseInsight.mockReset().mockResolvedValue(overview());
    api.licenseInsightUsers.mockReset().mockResolvedValue(page([]));
  });

  it("the Global Administrator reads the customer endpoints of their own organization", async () => {
    me = { ...customerAdmin, tenantId: TENANT, features: { licenseInsight: true } };
    render(<LicenseUsagePage />);

    expect(await screen.findByRole("heading", { level: 1, name: "Uso de licencias" })).toBeInTheDocument();
    expect(await screen.findByTestId("license-insight-cutoff")).toBeInTheDocument();
    expect(api.licenseInsight).toHaveBeenCalledWith(customerAdmin.organizations[0].id, "customer");
    expect(screen.queryByRole("button", { name: "Relanzar" })).not.toBeInTheDocument();
  });

  it("the consent notice links to the admin consent of the customer's own tenant", async () => {
    me = { ...customerAdmin, tenantId: TENANT, features: { licenseInsight: true } };
    api.licenseInsight.mockResolvedValue({ ...overview(), latestRun: { ...overview().latestRun!, id: "run-2", status: "ConsentRequired" } });
    render(<LicenseUsagePage />);

    const link = await screen.findByRole("link", { name: "Autorizar el insight de licencias" });
    expect(link.getAttribute("href")).toMatch(new RegExp(`^https://login\\.microsoftonline\\.com/${TENANT}/adminconsent\\?client_id=portal-app`));
  });

  it("anyone else (no Global Administrator, or the feature off) is told and nothing is read", () => {
    me = { ...customerUser, features: { licenseInsight: true } };
    const { unmount } = render(<LicenseUsagePage />);
    expect(screen.getByRole("alert")).toHaveTextContent("solo para el Administrador global");
    unmount();

    me = { ...customerAdmin, features: { licenseInsight: false } };
    render(<LicenseUsagePage />);
    expect(screen.getByRole("alert")).toHaveTextContent("solo para el Administrador global");
    expect(api.licenseInsight).not.toHaveBeenCalled();
  });
});
